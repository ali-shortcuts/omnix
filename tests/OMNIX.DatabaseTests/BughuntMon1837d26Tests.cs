using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-26 18:37. Backlog (18:07):
// sheet-token original length lost in producer. Root
// class: every journal producer pre-capped its identity
// tokens (PageSetup stage/sheet/range/property/value/
// valueKind/capability, Transition transition/status,
// Imperfection aspect/surface/expected/observed, Export
// kind inside operation) BEFORE the structured-field
// stamp measured them, so the recorded *Chars was the
// pre-cut length (or no stamp at all) and journal/mirror
// agreed on a false original.
internal static class BughuntMon1837d26Tests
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

    private static string Chars(JObject o, string field)
    {
        return o == null ? "null"
            : (o[field + "Chars"] ?? "absent").ToString();
    }

    public static void Run(Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1837d26-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string oldBase = Logger.OverrideBaseDir;
        string oldHost = Logger.HostName;
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            Logger.OverrideBaseDir = dir;
            Logger.HostName = "Excel";
            RuntimeDiagnosticJournal.BeginRequest(
                "Excel", false, 1, 0, false);

            RuntimeDiagnosticJournal.PageSetupWarning(
                "tool1837", Rep("stage_", 120),
                Rep("sheet_", 120), Rep("range_", 110),
                Rep("property_", 105), Rep("value_", 95),
                null);
            // Encoded sheet: 30x "abcd" space-joined =
            // 149 chars; _enc_ form is 5 + 29*6 + 4 = 183.
            var parts = new string[30];
            for (int i = 0; i < 30; i++) parts[i] = "abcd";
            RuntimeDiagnosticJournal.PageSetupParticle(
                "tool1837", "short_stage",
                string.Join(" ", parts), "A1",
                Rep("capability_", 130), true,
                "short_prop", Rep("valueKind_", 50),
                "apply_failed", null, null);
            RuntimeDiagnosticJournal.Transition(
                "plan", Rep("transition_", 100),
                "tool1837", null);
            RuntimeDiagnosticJournal.Imperfection(
                Rep("aspect_", 60), Rep("surface_", 110),
                Rep("expected_", 130),
                Rep("observed_", 140), null);
            RuntimeDiagnosticJournal.Export(
                Rep("kind_", 80), "failed", 1);
            RuntimeDiagnosticJournal.PageSetupWarning(
                "tool1837", "short_stage", "Sales",
                "A1", "short_prop", "short_value", null);

            string journal = Path.Combine(Logger.LogsDir,
                "runtime-events.jsonl");
            JObject warn = null, particle = null,
                trans = null, imperf = null,
                export = null, shortWarn = null;
            foreach (string line in
                     File.ReadAllLines(journal))
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                var o = JObject.Parse(line);
                string op = (string)o["operation"] ?? "";
                string st = (string)o["status"] ?? "";
                if (op == "page_setup" &&
                    st == "warning_continued" &&
                    o["stageChars"] != null) warn = o;
                if (op == "page_setup" &&
                    st == "warning_continued" &&
                    o["stageChars"] == null) shortWarn = o;
                if (op == "page_setup" &&
                    st == "apply_failed") particle = o;
                if (op == "plan_transition") trans = o;
                if (op == "imperfection") imperf = o;
                if (op.StartsWith("export_")) export = o;
            }
            check(Stamped(warn, "stage", 120) &&
                  Stamped(warn, "sheet", 120) &&
                  Stamped(warn, "range", 110) &&
                  Stamped(warn, "property", 105) &&
                  Stamped(warn, "value", 95) &&
                  warn != null &&
                  ((string)warn["sheet"] ?? "").Length == 80,
                "mon1837d26: PageSetupWarning producer" +
                " original lengths stage=" +
                Chars(warn, "stage") + " sheet=" +
                Chars(warn, "sheet") + " value=" +
                Chars(warn, "value"));
            check(Stamped(particle, "sheet", 183) &&
                  Stamped(particle, "valueKind", 50) &&
                  Stamped(particle, "capability", 130),
                "mon1837d26: encoded sheet/valueKind/" +
                "capability original lengths sheet=" +
                Chars(particle, "sheet") + " valueKind=" +
                Chars(particle, "valueKind"));
            check(Stamped(trans, "transition", 100) &&
                  Stamped(trans, "status", 100),
                "mon1837d26: Transition original lengths" +
                " transition=" + Chars(trans, "transition") +
                " status=" + Chars(trans, "status"));
            check(Stamped(imperf, "aspect", 60) &&
                  Stamped(imperf, "surface", 110) &&
                  Stamped(imperf, "expected", 130) &&
                  Stamped(imperf, "observed", 140),
                "mon1837d26: Imperfection original" +
                " lengths aspect=" + Chars(imperf, "aspect") +
                " observed=" + Chars(imperf, "observed"));
            check(Stamped(export, "operation", 87),
                "mon1837d26: Export kind original length" +
                " in operation=" + Chars(export, "operation"));
            check(shortWarn != null &&
                  shortWarn["stageTruncated"] == null &&
                  shortWarn["sheetTruncated"] == null &&
                  shortWarn["valueTruncated"] == null,
                "mon1837d26 guard: short producer tokens" +
                " unstamped");

            // Mirror agreement for the sheet backlog item.
            BugMonitor.FlushPending();
            JObject doc = JObject.Parse(File.ReadAllText(
                BugMonitor.BugFilePath));
            JObject mirror = null;
            foreach (JToken t in (JArray)doc["events"])
            {
                var ev = t as JObject;
                if (ev != null &&
                    (string)ev["operation"] == "page_setup" &&
                    ev["sheetChars"] != null &&
                    BugMonitor.SafeInt(ev["sheetChars"], 0)
                        == 120)
                    mirror = ev;
            }
            check(Stamped(mirror, "sheet", 120) &&
                  Stamped(mirror, "stage", 120) &&
                  Stamped(mirror, "value", 95),
                "mon1837d26: bug-doc mirror producer" +
                " lengths agree sheet=" +
                Chars(mirror, "sheet") + " value=" +
                Chars(mirror, "value"));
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
