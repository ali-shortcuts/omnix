using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Errors;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 22:07. Backlog: remaining
// journal/mirror disagreements (rich structured prefix,
// duplicate evidence past the cut, ErrorCode.None shadow,
// identity-stamp merge, evidence/officeVersion basis,
// rich summary/unsafe-unicode, dedupe elapsedMs,
// Diagnose duplicates, DiagnosticReport whitelist/pairing).
internal static class BughuntMon2207d26Tests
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

    private static JObject FindDetail(JArray events,
        string needle)
    {
        JObject found = null;
        foreach (JToken t in events)
        {
            var ev = t as JObject;
            string d = ev == null ? null
                : (string)ev["detail"];
            if (d != null && d.Contains(needle))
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
            "omnix-mon2207d26-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string oldBase = Logger.OverrideBaseDir;
        string oldHost = Logger.HostName;
        string oldOffice = Logger.OfficeVersion;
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
            Logger.OfficeVersion = "16.0";
            string trace = RuntimeDiagnosticJournal
                .BeginRequest("Excel", false, 1, 0, false);
            RuntimeDiagnosticJournal.SetProvider(
                "groq", "model-x");

            // Rich: structured fields past the evidence
            // cut, truncated summary, verbatim evidence.
            RuntimeDiagnosticJournal.UserVisibleOutcome(
                "notice", new string('a', 4500), "why_x",
                new string('p', 950) +
                ";stage=provider_call;errorCode=TIMEOUT");
            // Structured: duplicate evidence + alias
            // fields past the 900 detail cut.
            RuntimeDiagnosticJournal.Event(
                "dup_probe2207", null, "completed", null,
                null, "verified=true;failedWrites=1;pad=" +
                new string('x', 900) +
                ";tool=insert_table" +
                ";type=TimeoutException;verified=false" +
                ";failedWrites=5;capability=db.build" +
                ";skill=sk1;mode=plan");
            // ErrorCode.None must not shadow detail code.
            RuntimeDiagnosticJournal.Event(
                "none_probe2207", null, "completed", null,
                ErrorCode.None, "errorCode=TIMEOUT");
            // Identity stamp merge vs detail stamp.
            RuntimeDiagnosticJournal.Event(
                "stamp_probe2207_" + new string('e', 90),
                null, "failed", null, null,
                "operationChars=50;" +
                "operationTruncated=False");
            // Producer detail stamp in a short detail.
            RuntimeDiagnosticJournal.Event(
                "stamp2_probe2207", null, "failed", null,
                null, "detailTruncated=True;" +
                "detailChars=5000");
            // Rich unsafe unicode + evidence basis.
            RuntimeDiagnosticJournal.ChatText("user",
                "hi\u202Ethere\uFEFFx", "stage=chat");
            RuntimeDiagnosticJournal.UserVisibleOutcome(
                "error", "err text", "why_y",
                "  line1\nline2  ");
            // Rich truncated producer claim.
            RuntimeDiagnosticJournal.ChatText("user",
                "short", "truncated=True");
            // exceptionType explicit beats type alias.
            RuntimeDiagnosticJournal.Event(
                "type_probe2207", null, "failed", null,
                null, "type=Foo;exceptionType=Bar");
            // Outcome-failure severity on both sides.
            RuntimeDiagnosticJournal.Event(
                "sev_probe2207", null, "completed", null,
                null, "outcome=failure");
            // OfficeVersion normalization basis.
            Logger.OfficeVersion =
                "  " + new string('1', 50);
            RuntimeDiagnosticJournal.Event(
                "office_probe2207", null, "failed", null,
                null, null);
            Logger.OfficeVersion = "16.0";
            RuntimeDiagnosticJournal.CompleteRequest(
                trace, "success", 1, 0, true);
            // Dedupe elapsedMs refresh.
            BugMonitor.RecordStructured("warning", "tool",
                "dedupe2207", "failed", "slow probe",
                "elapsedMs=100", 100, null, "Excel",
                "16.0", trace, true);
            BugMonitor.RecordStructured("warning", "tool",
                "dedupe2207", "failed", "slow probe",
                "elapsedMs=5000", 5000, null, "Excel",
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

            JObject jRich = Find(journalEvents,
                "user_visible_outcome");
            // First rich event is the notice one; Find
            // returns last, so scan for stage instead.
            jRich = FindDetail(journalEvents,
                "evidence=ppp");
            JObject mRich = FindDetail(mirrorEvents,
                "evidence=ppp");
            check(jRich != null && mRich != null &&
                  Val(jRich, "stage") ==
                      "provider_call" &&
                  Val(mRich, "stage") ==
                      "provider_call" &&
                  Val(mRich, "errorCode") == "TIMEOUT" &&
                  Val(jRich, "critical") == "True" &&
                  Val(mRich, "critical") == "True" &&
                  Val(jRich, "summary") ==
                      Val(mRich, "summary") &&
                  Val(jRich, "summary")
                      .Contains("truncated") &&
                  Val(jRich, "evidence") ==
                      Val(mRich, "evidence") &&
                  Val(jRich, "evidenceChars") ==
                      Val(mRich, "evidenceChars") &&
                  Val(jRich, "severity") ==
                      Val(mRich, "severity") &&
                  Val(jRich, "threadId") != "absent" &&
                  Val(jRich, "processId") != "absent",
                "mon2207d26 rich: prefix/summary/" +
                "evidence agree stage=" +
                Val(mRich, "stage") + " code=" +
                Val(mRich, "errorCode") + " crit=" +
                Val(mRich, "critical") + " jSum=" +
                Val(jRich, "summary") + " mSum=" +
                Val(mRich, "summary"));

            JObject jDup = Find(journalEvents,
                "dup_probe2207");
            JObject mDup = Find(mirrorEvents,
                "dup_probe2207");
            check(Val(mDup, "tool") == "insert_table" &&
                  Val(mDup, "exceptionType") ==
                      "TimeoutException" &&
                  Val(jDup, "verified") == "False" &&
                  Val(mDup, "verified") == "False" &&
                  Val(mDup, "failedWrites") == "5" &&
                  Val(mDup, "capability") == "db.build" &&
                  Val(mDup, "skill") == "sk1" &&
                  Val(mDup, "mode") == "plan",
                "mon2207d26 dup: worst evidence past " +
                "cut mirror tool=" + Val(mDup, "tool") +
                " verified=" + Val(mDup, "verified") +
                " failed=" + Val(mDup, "failedWrites"));

            JObject jNone = Find(journalEvents,
                "none_probe2207");
            JObject mNone = Find(mirrorEvents,
                "none_probe2207");
            check(Val(jNone, "errorCode") == "TIMEOUT" &&
                  Val(mNone, "errorCode") == "TIMEOUT" &&
                  Val(mNone, "critical") == "True" &&
                  Val(jNone, "severity") == "warning" &&
                  Val(mNone, "severity") == "warning",
                "mon2207d26 none: detail code not " +
                "shadowed mirror=" +
                Val(mNone, "errorCode") + "/" +
                Val(mNone, "critical"));

            JObject jStamp = FindDetail(journalEvents,
                "operationChars=50");
            JObject mStamp = FindDetail(mirrorEvents,
                "operationChars=50");
            int opLen = ("stamp_probe2207_" +
                new string('e', 90)).Length;
            check(Val(jStamp, "operationChars") ==
                      opLen.ToString() &&
                  Val(mStamp, "operationChars") ==
                      opLen.ToString() &&
                  Val(mStamp, "operationTruncated") ==
                      "True",
                "mon2207d26 stamp: measured merge " +
                "journal=" +
                Val(jStamp, "operationChars") +
                " mirror=" +
                Val(mStamp, "operationChars"));

            JObject jStamp2 = Find(journalEvents,
                "stamp2_probe2207");
            JObject mStamp2 = Find(mirrorEvents,
                "stamp2_probe2207");
            check(Val(jStamp2, "detailTruncated") ==
                      "absent" &&
                  Val(mStamp2, "detailTruncated") ==
                      "absent" &&
                  Val(jStamp2, "detailChars") ==
                      "absent",
                "mon2207d26 stamp: producer detail " +
                "stamp removed both journal=" +
                Val(jStamp2, "detailTruncated"));

            JObject jChat = null, mChat = null;
            foreach (JToken t in journalEvents)
            {
                var ev = t as JObject;
                if (ev != null &&
                    Val(ev, "operation") == "chat_text" &&
                    Val(ev, "chatText")
                        .Contains("there"))
                    jChat = ev;
            }
            foreach (JToken t in mirrorEvents)
            {
                var ev = t as JObject;
                if (ev != null &&
                    Val(ev, "operation") == "chat_text" &&
                    Val(ev, "chatText")
                        .Contains("there"))
                    mChat = ev;
            }
            check(jChat != null && mChat != null &&
                  Val(jChat, "chatText") ==
                      Val(mChat, "chatText") &&
                  !Val(jChat, "chatText")
                      .Contains("\u202E") &&
                  Val(jChat, "recordedChars") ==
                      Val(mChat, "recordedChars"),
                "mon2207d26 rich: unsafe unicode " +
                "journal=" + Val(jChat, "chatText") +
                " mirror=" + Val(mChat, "chatText"));

            JObject jErr = FindDetail(journalEvents,
                "line1");
            JObject mErr = FindDetail(mirrorEvents,
                "line1");
            check(jErr != null && mErr != null &&
                  Val(jErr, "evidence") ==
                      Val(mErr, "evidence"),
                "mon2207d26 evidence: verbatim basis " +
                "journal=[" + Val(jErr, "evidence") +
                "] mirror=[" + Val(mErr, "evidence") +
                "]");

            JObject jShort = Find(journalEvents,
                "chat_text");
            JObject mShort = Find(mirrorEvents,
                "chat_text");
            check(Val(jShort, "truncated") == "True" &&
                  Val(mShort, "truncated") == "True",
                "mon2207d26 rich: truncated claim " +
                "sticky journal=" +
                Val(jShort, "truncated") + " mirror=" +
                Val(mShort, "truncated"));

            JObject jType = Find(journalEvents,
                "type_probe2207");
            JObject mType = Find(mirrorEvents,
                "type_probe2207");
            check(Val(jType, "exceptionType") == "Bar" &&
                  Val(mType, "exceptionType") == "Bar",
                "mon2207d26 type: explicit wins " +
                "journal=" + Val(jType, "exceptionType") +
                " mirror=" +
                Val(mType, "exceptionType"));

            JObject jSev = Find(journalEvents,
                "sev_probe2207");
            JObject mSev = Find(mirrorEvents,
                "sev_probe2207");
            check(Val(jSev, "severity") == "warning" &&
                  Val(mSev, "severity") == "warning" &&
                  Val(jSev, "event") ==
                      Val(mSev, "event"),
                "mon2207d26 severity: journal carries " +
                "it journal=" + Val(jSev, "severity") +
                " mirror=" + Val(mSev, "severity"));

            JObject jOff = Find(journalEvents,
                "office_probe2207");
            JObject mOff = Find(mirrorEvents,
                "office_probe2207");
            check(Val(jOff, "officeVersion") ==
                      Val(mOff, "officeVersion") &&
                  Val(jOff, "officeVersionChars") ==
                      Val(mOff, "officeVersionChars"),
                "mon2207d26 office: same basis " +
                "journal=[" +
                Val(jOff, "officeVersion") +
                "] mirror=[" +
                Val(mOff, "officeVersion") + "]");

            JObject mDed = Find(mirrorEvents,
                "dedupe2207");
            check(Val(mDed, "repeatCount") == "2" &&
                  Val(mDed, "durationMs") == "5000" &&
                  Val(mDed, "elapsedMs") == "5000",
                "mon2207d26 dedupe: elapsedMs refresh " +
                "repeat=" + Val(mDed, "repeatCount") +
                " elapsed=" + Val(mDed, "elapsedMs"));

            check(MonitorIntelligence.Diagnose("tool",
                      "op", "completed_verified",
                      "verified=true;verified=false")
                      .RootCause == "ambiguous_outcome" &&
                  MonitorIntelligence.Diagnose("tool",
                      "op", "completed_verified",
                      "verified=0").RootCause ==
                      "ambiguous_outcome" &&
                  MonitorIntelligence.Diagnose("tool",
                      "op", "completed_verified",
                      "failedWrites=9999999999")
                      .RootCause == "ambiguous_outcome",
                "mon2207d26 diagnose: worst duplicate " +
                "wins over verified success");

            var rows = new List<JObject>
            {
                new JObject
                {
                    ["event"] = "pane_visible_verified",
                    ["traceId"] = "no-trace",
                    ["sessionId"] = "0123456789abcdef",
                    ["status"] = "shown",
                    ["errorType"] = "TimeoutException"
                },
                new JObject
                {
                    ["event"] = "write_apply_start",
                    ["traceId"] = "no-trace",
                    ["sessionId"] = "0123456789abcdef",
                    ["status"] = "start",
                    ["stepId"] = "step_a2207"
                },
                new JObject
                {
                    ["event"] = "write_apply_start",
                    ["traceId"] = "no-trace",
                    ["sessionId"] = "0123456789abcdef",
                    ["status"] = "start",
                    ["stepId"] = "step_b2207"
                },
                new JObject
                {
                    ["event"] = "write_apply_end",
                    ["traceId"] = "no-trace",
                    ["sessionId"] = "0123456789abcdef",
                    ["status"] = "end",
                    ["stepId"] = "step_c2207"
                },
                new JObject
                {
                    ["event"] = "write_apply_end",
                    ["traceId"] = "no-trace",
                    ["sessionId"] = "0123456789abcdef",
                    ["status"] = "end",
                    ["stepId"] = "step_b2207"
                }
            };
            JObject diag = DiagnosticReport.Analyze(rows);
            JObject req = (JObject)
                ((JArray)diag["requests"])[0];
            bool paneKept = false;
            bool errorTypeKept = false;
            foreach (JToken t in (JArray)req["timeline"])
            {
                var f = t as JObject;
                if (f == null) continue;
                if (Val(f, "event") ==
                    "pane_visible_verified")
                {
                    paneKept = true;
                    errorTypeKept =
                        Val(f, "errorType") ==
                        "TimeoutException";
                }
            }
            string unmatched = null;
            foreach (JToken t in (JArray)req["findings"])
            {
                var f = t as JObject;
                if (f != null &&
                    Val(f, "code") ==
                    "stage_without_end_event")
                    unmatched = Val(f, "stepId");
            }
            check(paneKept && errorTypeKept &&
                  unmatched == "step_a2207",
                "mon2207d26 diagnostic: pane proof + " +
                "errorType kept, unmatched end does " +
                "not consume step_a pane=" + paneKept +
                " errorType=" + errorTypeKept +
                " unmatched=" + unmatched);
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            Logger.OverrideBaseDir = oldBase;
            Logger.HostName = oldHost;
            Logger.OfficeVersion = oldOffice;
            valueProp.SetValue(currentLocal, oldCurrent,
                null);
            completedField.SetValue(null, oldCompleted);
            try { Directory.Delete(dir, true); }
            catch { }
        }
    }
}
