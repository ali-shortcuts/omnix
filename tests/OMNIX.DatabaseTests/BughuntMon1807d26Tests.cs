using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 18:07. Backlog from 1737: the
// journal side lacks the new identity truncation particles
// (dual agreement incomplete). Journal SafeToken caps
// (operation/event 80, status 80, tool 100, host 40,
// provider 80, model 160, capability 100, skill 160,
// mode 32, structured tokens 100, rich kind 60/role 40/
// why 80) and the summary 240 cut were silent, officeVersion
// was recorded raw/unbounded, and the BugMonitor mirror
// received pre-cleaned identity so its 1737 stamps never
// fired (or fired with the pre-cut length) for
// journal-originated events.
internal static class BughuntMon1807d26Tests
{
    private static string Rep(string pattern, int length)
    {
        var sb = new System.Text.StringBuilder();
        while (sb.Length < length) sb.Append(pattern);
        return sb.ToString().Substring(0, length);
    }

    private static JObject FindDoc(JObject doc,
        string operation)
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

    private static bool Stamped(JObject o, string field,
        int chars)
    {
        return o != null &&
            BugMonitor.SafeBool(o[field + "Truncated"]) &&
            BugMonitor.SafeInt(o[field + "Chars"], 0) == chars;
    }

    public static void Run(Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1807d26-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string oldBase = Logger.OverrideBaseDir;
        string oldOffice = Logger.OfficeVersion;
        string oldHost = Logger.HostName;
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            Logger.OverrideBaseDir = dir;
            Logger.HostName = "Excel";
            Logger.OfficeVersion = Rep("16.0.17928.", 60);

            string trace = RuntimeDiagnosticJournal
                .BeginRequest(Rep("host_", 60), false, 1, 0,
                    false);
            RuntimeDiagnosticJournal.SetProvider(
                Rep("provider_", 120), Rep("model_", 200));
            RuntimeDiagnosticJournal.Event(
                Rep("operation_", 120), Rep("tool_", 150),
                Rep("status_", 90), null, null,
                "capability=" + Rep("capability_", 120) +
                ";skill=" + Rep("skill_", 200) +
                ";mode=" + Rep("mode_", 50) +
                ";stage=" + Rep("stage_", 150));
            RuntimeDiagnosticJournal.Event(
                "short_op1807", "short_tool", "failed",
                null, null, "capability=short_cap");
            RuntimeDiagnosticJournal.UserVisibleOutcome(
                Rep("kind_", 90), "visible1807",
                Rep("why_", 120), null);
            RuntimeDiagnosticJournal.ChatText(
                Rep("role_", 70), "chat1807", null);
            RuntimeDiagnosticJournal.CompleteRequest(
                trace, "done", 0, 0, true);

            string journal = Path.Combine(Logger.LogsDir,
                "runtime-events.jsonl");
            JObject longEv = null, shortEv = null,
                richEv = null, chatEv = null;
            foreach (string line in
                     File.ReadAllLines(journal))
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                var o = JObject.Parse(line);
                if (o["operationChars"] != null)
                    longEv = o;
                if ((string)o["operation"] ==
                    "short_op1807")
                    shortEv = o;
                if ((string)o["event"] ==
                    "user_visible_outcome")
                    richEv = o;
                if ((string)o["event"] == "chat_text")
                    chatEv = o;
            }
            check(Stamped(longEv, "operation", 120) &&
                  Stamped(longEv, "status", 90) &&
                  Stamped(longEv, "tool", 150) &&
                  Stamped(longEv, "host", 60) &&
                  Stamped(longEv, "provider", 120) &&
                  Stamped(longEv, "model", 200) &&
                  Stamped(longEv, "officeVersion", 60) &&
                  Stamped(longEv, "capability", 120) &&
                  Stamped(longEv, "skill", 200) &&
                  Stamped(longEv, "mode", 50) &&
                  Stamped(longEv, "stage", 150) &&
                  longEv != null &&
                  BugMonitor.SafeBool(
                      longEv["summaryTruncated"]) &&
                  BugMonitor.SafeInt(
                      longEv["summaryChars"], 0) > 240 &&
                  ((string)longEv["officeVersion"] ?? "")
                      .Length <= 40,
                "mon1807d26: journal identity caps" +
                " stamped op=" + (longEv == null ? "null"
                    : (longEv["operationChars"] ?? "absent")
                        .ToString()) +
                " host=" + (longEv == null ? "null"
                    : (longEv["hostChars"] ?? "absent")
                        .ToString()) +
                " summary=" + (longEv == null ? "null"
                    : (longEv["summaryChars"] ?? "absent")
                        .ToString()));
            check(shortEv != null &&
                  shortEv["operationTruncated"] == null &&
                  shortEv["statusTruncated"] == null &&
                  shortEv["toolTruncated"] == null &&
                  shortEv["capabilityTruncated"] == null &&
                  shortEv["summaryTruncated"] == null,
                "mon1807d26 guard: short journal" +
                " identity unstamped");
            check(Stamped(richEv, "status", 90) &&
                  Stamped(richEv, "whyNoValidAnswer", 120) &&
                  Stamped(richEv, "provider", 120) &&
                  Stamped(richEv, "model", 200) &&
                  Stamped(chatEv, "status", 70),
                "mon1807d26: journal rich kind/role/why" +
                " caps stamped");

            // Mirror agreement: bug doc carries the same
            // original lengths, not the pre-cut ones.
            BugMonitor.FlushPending();
            JObject doc = JObject.Parse(File.ReadAllText(
                BugMonitor.BugFilePath));
            JObject mirror = longEv == null ? null
                : FindDoc(doc,
                    (string)longEv["operation"]);
            check(Stamped(mirror, "operation", 120) &&
                  Stamped(mirror, "status", 90) &&
                  Stamped(mirror, "tool", 150) &&
                  Stamped(mirror, "host", 60) &&
                  Stamped(mirror, "provider", 120) &&
                  Stamped(mirror, "model", 200) &&
                  Stamped(mirror, "officeVersion", 60) &&
                  Stamped(mirror, "capability", 120) &&
                  Stamped(mirror, "skill", 200) &&
                  Stamped(mirror, "mode", 50) &&
                  Stamped(mirror, "stage", 150) &&
                  mirror != null &&
                  BugMonitor.SafeBool(
                      mirror["summaryTruncated"]) &&
                  BugMonitor.SafeInt(
                      mirror["summaryChars"], 0) ==
                      BugMonitor.SafeInt(
                          longEv["summaryChars"], -1),
                "mon1807d26: bug-doc mirror identity" +
                " chars agree with journal host=" +
                (mirror == null ? "null"
                    : (mirror["hostChars"] ?? "absent")
                        .ToString()) +
                " provider=" + (mirror == null ? "null"
                    : (mirror["providerChars"] ?? "absent")
                        .ToString()));
            JObject richMirror =
                FindDoc(doc, "user_visible_outcome");
            check(Stamped(richMirror, "status", 90) &&
                  Stamped(richMirror,
                      "whyNoValidAnswer", 120) &&
                  Stamped(richMirror, "provider", 120) &&
                  Stamped(richMirror, "model", 200),
                "mon1807d26: bug-doc rich mirror chars" +
                " agree");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            Logger.OverrideBaseDir = oldBase;
            Logger.OfficeVersion = oldOffice;
            Logger.HostName = oldHost;
            try { Directory.Delete(dir, true); }
            catch { }
        }
    }
}
