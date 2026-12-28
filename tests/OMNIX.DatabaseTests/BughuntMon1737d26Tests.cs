using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Diagnostics;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 17:37. Fresh fidelity particles:
// identity-token caps (operation/category/status/traceId/host)
// and officeVersion cut silently in BuildEvent/RecordStructured
// (and RecordError pre-cleaned the operation, losing the
// original length); installer-event import cut summary/message/
// identity and capped duration silently; environment snapshot
// overwrote colliding addinLoadBehavior keys and cut hints/env
// fields silently; export string caps (8000/32000) and the
// malformed-line 500 cap lost the original length.
internal static class BughuntMon1737d26Tests
{
    private static JObject Doc()
    {
        BugMonitor.FlushPending();
        return JObject.Parse(
            File.ReadAllText(BugMonitor.BugFilePath));
    }

    private static JObject FindBySummary(JObject doc,
        string summary)
    {
        JObject found = null;
        foreach (JToken t in (JArray)doc["events"])
        {
            var ev = t as JObject;
            if (ev != null &&
                (string)ev["summary"] == summary)
                found = ev;
        }
        return found;
    }

    private static JObject FindByOperation(JObject doc,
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

    private static string Rep(string pattern, int length)
    {
        var sb = new System.Text.StringBuilder();
        while (sb.Length < length) sb.Append(pattern);
        return sb.ToString().Substring(0, length);
    }

    public static void Run(Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1737d26-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            Logger.HostName = "Excel";
            Logger.OfficeVersion = "16.0";

            // 1. Identity caps silent.
            BugMonitor.RecordStructured("warning",
                Rep("category_", 50), Rep("operation_", 120),
                Rep("status_", 90), "identity1737", null,
                0, null, Rep("host_", 60),
                Rep("16.0.17928.", 60), Rep("trace_", 120),
                true);
            BugMonitor.RecordError(Rep("error_source_", 120),
                "record error identity1737",
                new InvalidOperationException("boom1737"),
                "Excel", "16.0");
            BugMonitor.RecordStructured("warning", "agent",
                "short_op1737", "failed", "short1737",
                null, 0, null, "Excel", "16.0",
                "trace1737", true);
            JObject doc = Doc();
            JObject idEv = FindBySummary(doc,
                "identity1737");
            check(idEv != null &&
                  BugMonitor.SafeBool(
                      idEv["operationTruncated"]) &&
                  BugMonitor.SafeInt(
                      idEv["operationChars"], 0) == 120 &&
                  BugMonitor.SafeBool(
                      idEv["categoryTruncated"]) &&
                  BugMonitor.SafeInt(
                      idEv["categoryChars"], 0) == 50 &&
                  BugMonitor.SafeBool(
                      idEv["statusTruncated"]) &&
                  BugMonitor.SafeInt(
                      idEv["statusChars"], 0) == 90 &&
                  BugMonitor.SafeBool(
                      idEv["traceIdTruncated"]) &&
                  BugMonitor.SafeInt(
                      idEv["traceIdChars"], 0) == 120 &&
                  BugMonitor.SafeBool(
                      idEv["hostTruncated"]) &&
                  BugMonitor.SafeInt(
                      idEv["hostChars"], 0) == 60 &&
                  BugMonitor.SafeBool(
                      idEv["officeVersionTruncated"]) &&
                  BugMonitor.SafeInt(
                      idEv["officeVersionChars"], 0) == 60,
                "mon1737d26: identity truncation stamped" +
                " op=" + (idEv == null ? "null"
                    : (idEv["operationChars"] ?? "absent")
                        .ToString()));
            JObject errEv = FindBySummary(doc,
                "record error identity1737");
            check(errEv != null &&
                  BugMonitor.SafeBool(
                      errEv["operationTruncated"]) &&
                  BugMonitor.SafeInt(
                      errEv["operationChars"], 0) == 120,
                "mon1737d26: RecordError operation" +
                " original length kept");
            JObject shortEv = FindBySummary(doc,
                "short1737");
            check(shortEv != null &&
                  shortEv["operationTruncated"] == null &&
                  shortEv["categoryTruncated"] == null &&
                  shortEv["statusTruncated"] == null &&
                  shortEv["traceIdTruncated"] == null &&
                  shortEv["hostTruncated"] == null &&
                  shortEv["officeVersionTruncated"] == null,
                "mon1737d26 guard: short identity" +
                " unstamped");

            // 2. Installer import caps silent.
            File.WriteAllText(
                BugMonitor.InstallEventsPath,
                "{\"severity\":\"error\",\"category\":\"" +
                Rep("category_", 50) +
                "\",\"operation\":\"" +
                Rep("operation_", 120) +
                "\",\"status\":\"" + Rep("status_", 90) +
                "\",\"summary\":\"" + Rep("installer summary words ", 400) +
                "\",\"message\":\"" + Rep("installer message words ", 900) +
                "\",\"durationMs\":" +
                (30L * 24 * 60 * 60 * 1000 + 5000) +
                "}\n");
            check(BugMonitor.ImportInstallEvents(),
                "mon1737d26: install import ran");
            doc = Doc();
            JObject impEv = FindByOperation(doc,
                "install_events_import");
            JArray imported = impEv == null ? null
                : impEv["installEvents"] as JArray;
            JObject imp0 = imported != null &&
                imported.Count > 0
                ? imported[0] as JObject : null;
            check(imp0 != null &&
                  BugMonitor.SafeBool(
                      imp0["summaryTruncated"]) &&
                  BugMonitor.SafeInt(
                      imp0["summaryChars"], 0) == 400 &&
                  BugMonitor.SafeBool(
                      imp0["messageTruncated"]) &&
                  BugMonitor.SafeInt(
                      imp0["messageChars"], 0) == 900 &&
                  BugMonitor.SafeBool(
                      imp0["durationMsCapped"]) &&
                  BugMonitor.SafeBool(
                      imp0["operationTruncated"]) &&
                  BugMonitor.SafeInt(
                      imp0["operationChars"], 0) == 120 &&
                  BugMonitor.SafeBool(
                      imp0["categoryTruncated"]) &&
                  BugMonitor.SafeInt(
                      imp0["categoryChars"], 0) == 50 &&
                  BugMonitor.SafeBool(
                      imp0["statusTruncated"]) &&
                  BugMonitor.SafeInt(
                      imp0["statusChars"], 0) == 90,
                "mon1737d26: installer import caps" +
                " stamped");

            // 3. Environment snapshot: colliding keys
            // dropped, hint/env cuts silent.
            var env = new EnvironmentInfo
            {
                CurrentHost = new string('h', 60),
                OfficeVersionRaw = new string('v', 60),
                OfficeProduct = new string('p', 200),
                WindowsDisplay = new string('w', 50),
                WindowsBuild = 22631,
                ExcelInstalled = true,
                DotNet48OrLater = true,
                VstoRuntimePresent = true
            };
            env.AddinLoadBehavior["A B"] = 0;
            env.AddinLoadBehavior["AB"] = 2;
            env.AddinLoadBehavior[new string('k', 600)] = 0;
            JObject snap =
                BugMonitor.EnvironmentSnapshot(env);
            var load = snap["addinLoadBehavior"] as JObject;
            var truncFields =
                snap["truncatedFields"] as JArray;
            string truncText = truncFields == null ? ""
                : truncFields.ToString();
            check(load != null && load.Count == 3 &&
                  truncText.Contains("officeProduct") &&
                  truncText.Contains("windowsDisplay") &&
                  truncText.Contains("officeVersion") &&
                  truncText.Contains("host") &&
                  truncText.Contains("hintsEn") &&
                  truncText.Contains("addinLoadBehavior"),
                "mon1737d26: env snapshot collisions kept" +
                " + cuts stamped load=" +
                (load == null ? -1 : load.Count) +
                " fields=" + truncText);
            var cleanEnv = new EnvironmentInfo
            {
                CurrentHost = "Excel",
                OfficeVersionRaw = "16.0.1",
                WindowsBuild = 22631,
                ExcelInstalled = true,
                DotNet48OrLater = true,
                VstoRuntimePresent = true
            };
            cleanEnv.AddinLoadBehavior["Excel"] = 3;
            JObject cleanSnap =
                BugMonitor.EnvironmentSnapshot(cleanEnv);
            check(cleanSnap["truncatedFields"] == null,
                "mon1737d26 guard: clean env snapshot" +
                " unstamped");

            // 4. Export string caps + malformed line.
            string malformed = new string('x', 900);
            File.WriteAllText(
                Path.Combine(dir, "errors.jsonl"),
                "{\"note\":\"" + new string('n', 9000) +
                "\",\"chatText\":\"" +
                new string('y', 40000) + "\"}\n" +
                malformed + "\n");
            JObject report =
                BugMonitor.BuildSendableReport();
            var recent = report["recentStructuredErrors"]
                as JArray;
            JObject noteEv = null;
            JObject malEv = null;
            if (recent != null)
                foreach (JToken t in recent)
                {
                    var o = t as JObject;
                    if (o == null) continue;
                    if (o["note"] != null) noteEv = o;
                    if (o["malformedLine"] != null)
                        malEv = o;
                }
            string note = noteEv == null ? ""
                : (string)noteEv["note"] ?? "";
            string chat = noteEv == null ? ""
                : (string)noteEv["chatText"] ?? "";
            check(note.EndsWith(
                      "<truncated from 9000 chars>") &&
                  note.Length <= 8000 &&
                  chat.EndsWith(
                      "<truncated from 40000 chars>") &&
                  chat.Length <= 32000,
                "mon1737d26: export string caps carry" +
                " original length noteLen=" + note.Length +
                " chatLen=" + chat.Length);
            check(malEv != null &&
                  BugMonitor.SafeBool(
                      malEv["malformedLineTruncated"]) &&
                  BugMonitor.SafeInt(
                      malEv["malformedLineChars"], 0) == 900,
                "mon1737d26: malformed line cap stamped");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            try { Directory.Delete(dir, true); }
            catch { }
        }
    }
}
