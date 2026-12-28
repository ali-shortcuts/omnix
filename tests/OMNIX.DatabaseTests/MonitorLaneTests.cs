using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane: PageSetup guard (snapshot/attempted/applied/
// readback/rollback, explicit throws vs cosmetic continues), typed
// PageSetup postconditions, plan/skill transition ledger particles,
// dropped-event breakdown by reason, activity emitted->rendered
// correlation by activityId, imperfection particles.
internal static class MonitorLaneTests
{
    private static JObject Parse(string text)
    {
        using (var reader = new JsonTextReader(new StringReader(text))
            { DateParseHandling = DateParseHandling.None })
            return JObject.Load(reader);
    }

    private static string ReadSource(string relative)
    {
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 8 && dir != null; i++)
        {
            string candidate = Path.Combine(dir, relative);
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
            dir = Path.GetDirectoryName(dir);
        }
        // Tests run from the repo in CI/dev; fall back to cwd walk.
        dir = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && dir != null; i++)
        {
            string candidate = Path.Combine(dir, relative);
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
            dir = Path.GetDirectoryName(dir);
        }
        return "";
    }

    public static void Run(Action<bool, string> check)
    {
        if (check == null) return;
        TypedValues(check);
        GuardExplicit(check);
        GuardCosmeticAndGroup(check);
        ParticlesAndLedger(check);
        SourceContracts(check);
    }

    private static void TypedValues(Action<bool, string> check)
    {
        check(PageSetupValue.Matches(false, false,
                  PageSetupValue.Bool, 0) &&
              PageSetupValue.Matches(-1, true,
                  PageSetupValue.Bool, 0) &&
              !PageSetupValue.Matches(true, 0,
                  PageSetupValue.Bool, 0),
            "lane: bool matches incl Word -1/0");
        check(PageSetupValue.Matches(2, 2L, PageSetupValue.Enum, 0) &&
              !PageSetupValue.Matches(1, 2, PageSetupValue.Enum, 0),
            "lane: enum numeric match");
        check(PageSetupValue.Matches(54.0, 54.005,
                  PageSetupValue.Double, 0) &&
              !PageSetupValue.Matches(54.0, 60.0,
                  PageSetupValue.Double, 0),
            "lane: double tolerance");
        check(PageSetupValue.Matches("$A$1:$B$9", "'Sheet1'!$A$1:$B$9",
                  PageSetupValue.Range, 0) &&
              PageSetupValue.Matches("", null,
                  PageSetupValue.Range, 0) &&
              !PageSetupValue.Matches("A1:B9", "A1:C9",
                  PageSetupValue.Range, 0),
            "lane: range normalized match, empty==null");
        check(PageSetupValue.Matches("footer", "footer\r\a",
                  PageSetupValue.Text, 0),
            "lane: Word header text paragraph marks trimmed");
        check(PageSetupValue.Format("secret footer text",
                  PageSetupValue.Text) == "chars:18",
            "lane: header/footer text recorded as length only");
        check(PageSetupCheck.IsProperty("FitToPagesTall") &&
              !PageSetupCheck.IsProperty("Nope") &&
              PageSetupCheck.IsTypedValue("enum", "string", 9) &&
              PageSetupCheck.IsTypedValue("enum", "integer", 0) &&
              !PageSetupCheck.IsTypedValue("bool", "string", 4) &&
              !PageSetupCheck.IsTypedValue("int", "float", 0) &&
              PageSetupCheck.IsTypedValue("double", "float", 0) &&
              !PageSetupCheck.IsTypedValue("bogus", "string", 1),
            "lane: typed page_setup postcondition shape");
    }

    private static void GuardExplicit(Action<bool, string> check)
    {
        object zoom = 100;
        bool ok = PageSetupGuard.Execute("execute_office_capability",
            "page_setup", "Sheet1", "unknown", "page.fit", true,
            new[]
            {
                new PageSetupSpec("Zoom", PageSetupValue.Bool, false,
                    () => zoom, v => zoom = v)
            });
        check(ok && (bool)zoom == false,
            "lane: explicit guard applies and verifies");

        // Apply failure: explicit throws, snapshot restored.
        object tall = 1;
        bool threw = false;
        try
        {
            PageSetupGuard.Execute("execute_office_capability",
                "page_setup", "Sheet1", "unknown", "page.fit", true,
                new[]
                {
                    new PageSetupSpec("FitToPagesTall",
                        PageSetupValue.Int, 0,
                        () => tall,
                        v =>
                        {
                            if (Convert.ToInt32(v) == 0)
                                throw new InvalidOperationException(
                                    "rejected");
                            tall = v;
                        })
                });
        }
        catch (InvalidOperationException) { threw = true; }
        check(threw && Convert.ToInt32(tall) == 1,
            "lane: explicit apply failure throws, value untouched");

        // Read-back mismatch (setter silently keeps old): rollback
        // to snapshot and throw with exact expected/observed.
        object wide = 2;
        string message = "";
        try
        {
            PageSetupGuard.Execute("execute_office_capability",
                "page_setup", "Sheet1", "unknown", "page.fit", true,
                new[]
                {
                    new PageSetupSpec("FitToPagesWide",
                        PageSetupValue.Int, 1,
                        () => wide, v => { /* silently ignored */ })
                });
        }
        catch (InvalidOperationException ex) { message = ex.Message; }
        check(message.Contains("expected 1") &&
              message.Contains("read back 2") &&
              message.Contains("restored"),
            "lane: explicit readback mismatch throws exact values");

        // Snapshot failure: nothing applied, explicit throws.
        bool applied = false;
        threw = false;
        try
        {
            PageSetupGuard.Execute("execute_office_capability",
                "page_setup", "Sheet1", "unknown", "page.fit", true,
                new[]
                {
                    new PageSetupSpec("Zoom", PageSetupValue.Bool,
                        false,
                        () => { throw new InvalidOperationException(
                            "unreadable"); },
                        v => applied = true)
                });
        }
        catch (InvalidOperationException) { threw = true; }
        check(threw && !applied,
            "lane: explicit snapshot failure applies nothing");
    }

    private static void GuardCosmeticAndGroup(
        Action<bool, string> check)
    {
        // Cosmetic: failure returns false, never throws (DB build
        // continues), snapshot restored.
        object tall = 3;
        bool ok = PageSetupGuard.Execute("build_database", "db-lists",
            "Lists", "A1:B9", null, false,
            new[]
            {
                new PageSetupSpec("FitToPagesTall",
                    PageSetupValue.Int, 0,
                    () => tall,
                    v =>
                    {
                        if (Convert.ToInt32(v) == 0)
                            throw new InvalidOperationException(
                                "rejected");
                        tall = v;
                    })
            });
        check(!ok && Convert.ToInt32(tall) == 3,
            "lane: cosmetic failure warns-continues, restored");

        // Group: second property fails -> first rolled back too.
        object a = "portrait", b = 1;
        bool threw = false;
        try
        {
            PageSetupGuard.Execute("execute_office_capability",
                "page_setup", "Sheet1", "unknown", "page.fit", true,
                new[]
                {
                    new PageSetupSpec("Orientation",
                        PageSetupValue.Str, "landscape",
                        () => a, v => a = v),
                    new PageSetupSpec("FitToPagesTall",
                        PageSetupValue.Int, 0,
                        () => b,
                        v =>
                        {
                            if (Convert.ToInt32(v) == 0)
                                throw new InvalidOperationException(
                                    "rejected");
                            b = v;
                        })
                });
        }
        catch (InvalidOperationException) { threw = true; }
        check(threw && (string)a == "portrait" &&
              Convert.ToInt32(b) == 1,
            "lane: group failure rolls back earlier properties");
    }

    private static void ParticlesAndLedger(Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-monitor-lane-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            Logger.HostName = "Excel";
            Logger.OfficeVersion = "16.0";
            RuntimeDiagnosticJournal.BeginRequest(
                "Excel", true, 10, 0, false);
            RuntimeDiagnosticJournal.SetProvider("nvidia", "model-x");

            object zoom = 100;
            PageSetupGuard.Execute("execute_office_capability",
                "page_setup", "Sheet1", "A1:B9", "page.fit", true,
                new[]
                {
                    new PageSetupSpec("Zoom", PageSetupValue.Bool,
                        false, () => zoom, v => zoom = v)
                });

            RuntimeDiagnosticJournal.Transition("plan", "submitted",
                "execute_office_capability",
                "stepId=s1;stepIndex=1;stepCount=2;" +
                "capability=page.fit;checkKinds=page_setup;" +
                "checkCount=1;provenance=model;" +
                "fromState=none;toState=submitted;attempt=0");
            RuntimeDiagnosticJournal.Transition("plan",
                "check_passed", "page_setup",
                "stepId=s1;checkKind=page_setup;" +
                "provenance=compiled_native;property=Zoom;" +
                "fromState=applied;toState=verified");
            RuntimeDiagnosticJournal.Transition("skill", "gate_pass",
                "build_database",
                "skill=excel-database;version=1;provenance=gate;" +
                "fromState=loaded;toState=gate_passed");

            long activityId =
                RuntimeDiagnosticJournal.NextActivityId();
            RuntimeDiagnosticJournal.Event("activity", null,
                "stage_execution", 5, null,
                "activityId=" + activityId + ";kind=stage");
            RuntimeDiagnosticJournal.ActivityDisplay(activityId,
                "shown", "phase=stage_execution;lines=3");
            long droppedId =
                RuntimeDiagnosticJournal.NextActivityId();
            RuntimeDiagnosticJournal.ActivityDisplay(droppedId,
                "not_shown", "reason=not_busy;phase=complete");
            check(droppedId == activityId + 1,
                "lane: activity ids monotonic");

            RuntimeDiagnosticJournal.Imperfection("layout",
                "build_database", "score100", "score80",
                "issues=2");
            RuntimeDiagnosticJournal.Imperfection("color",
                "pane", "theme_accent", "hardcoded_white", null);

            // Dedupe + dropped breakdown.
            BugMonitor.RecordStructured("warning", "tool",
                "tool_execute_end", "failed", "failed once",
                "tool=build_database", 1, null, "Excel", "16.0",
                null, true);
            BugMonitor.RecordStructured("warning", "tool",
                "tool_execute_end", "failed", "failed once",
                "tool=build_database", 1, null, "Excel", "16.0",
                null, true);
            RuntimeDiagnosticJournal.CompleteRequest(
                RuntimeDiagnosticJournal.CurrentTraceId, "success", 1, 0, true);
            check(BugMonitor.FlushPending(), "lane: events flush");

            JObject doc = Parse(File.ReadAllText(
                BugMonitor.BugFilePath));
            var events = (JArray)doc["events"];
            var statuses = new List<string>();
            JObject readback = null, planSubmitted = null,
                emitted = null, rendered = null, imperfection = null;
            foreach (JToken token in events)
            {
                var ev = (JObject)token;
                string op = (string)ev["operation"];
                string status = (string)ev["status"];
                if (op == "page_setup") statuses.Add(status);
                if (op == "page_setup" &&
                    status == "readback_verified") readback = ev;
                if (op == "plan_transition" &&
                    status == "submitted") planSubmitted = ev;
                if (op == "activity") emitted = ev;
                if (op == "activity_display" &&
                    status == "shown") rendered = ev;
                if (op == "imperfection" &&
                    (string)ev["aspect"] == "layout")
                    imperfection = ev;
            }
            check(statuses.Contains("snapshot") &&
                  statuses.Contains("attempted") &&
                  statuses.Contains("applied") &&
                  statuses.Contains("readback_verified") &&
                  statuses.Contains("verified"),
                "lane: full PageSetup particle chain recorded");
            check(readback != null &&
                  (string)readback["property"] == "Zoom" &&
                  (string)readback["valueKind"] == "zoom" &&
                  (string)readback["expected"] == "false" &&
                  (string)readback["observed"] == "false" &&
                  readback["verified"].Type == JTokenType.Boolean &&
                  (bool)readback["verified"] &&
                  (bool)readback["explicit"] &&
                  (bool)readback["critical"] &&
                  (string)readback["capability"] == "page.fit" &&
                  (string)readback["sheet"] == "Sheet1" &&
                  (string)readback["range"] == "A1:B9" &&
                  (string)readback["provider"] == "nvidia" &&
                  (string)readback["model"] == "model-x",
                "lane: readback particle exact typed fields");
            check(planSubmitted != null &&
                  (string)planSubmitted["stepId"] == "s1" &&
                  (long)planSubmitted["stepIndex"] == 1 &&
                  (long)planSubmitted["stepCount"] == 2 &&
                  (string)planSubmitted["checkKinds"] ==
                      "page_setup" &&
                  (long)planSubmitted["checkCount"] == 1 &&
                  (string)planSubmitted["provenance"] == "model" &&
                  (bool)planSubmitted["critical"],
                "lane: plan ledger step identity + provenance");
            check(emitted != null && rendered != null &&
                  (long)emitted["activityId"] == activityId &&
                  (long)rendered["activityId"] == activityId,
                "lane: activity emitted->rendered same activityId");
            check(imperfection != null &&
                  (string)imperfection["category"] ==
                      "imperfection" &&
                  (string)imperfection["expected"] == "score100" &&
                  (string)imperfection["observed"] == "score80" &&
                  (string)imperfection["outcome"] == "other",
                "lane: imperfection particle, not a failure outcome");

            JObject summary = (JObject)doc["summary"];
            check(summary["droppedByReason"] != null &&
                  (int)summary["droppedByReason"]
                      ["deduped_repeat"] >= 1 &&
                  summary["droppedCriticalEvents"] != null,
                "lane: dropped breakdown by reason in summary");
            check((int)summary["byTransition"]["submitted"] >= 1 &&
                  (int)summary["byCheckKind"]["page_setup"] >= 1 &&
                  (int)summary["byProvenance"]["compiled_native"] >= 1 &&
                  (int)summary["byAspect"]["layout"] >= 1 &&
                  (int)summary["byPageSetupPropertyStatus"]
                      ["Zoom:readback_verified"] >= 1,
                "lane: summary transition/check/provenance/aspect");
            JObject report = BugMonitor.BuildSendableReport();
            check(report["droppedByReason"] != null,
                "lane: sendable report carries dropped breakdown");
            // Activity correlation summary: the emitted+shown pair
            // matches by activityId; the not_shown orphan (no
            // emission) is counted, not silently paired.
            JObject corr = (JObject)summary["activityCorrelation"];
            check(corr != null && (int)corr["emitted"] >= 1 &&
                  (int)corr["matchedShown"] >= 1 &&
                  (int)corr["notShown"] >= 1 &&
                  (int)corr["displayWithoutEmission"] >= 1 &&
                  (int)corr["emittedWithoutDisplay"] ==
                      (int)corr["emitted"] -
                      (int)corr["matchedShown"] -
                      (int)corr["matchedNotShown"],
                "lane: activity correlation matched/orphan counts");

            // DiagnosticReport retains the new particles.
            var rows = new List<JObject>();
            foreach (JToken token in events)
            {
                var ev = (JObject)token;
                rows.Add(new JObject
                {
                    ["event"] = (string)ev["operation"],
                    ["traceId"] = (string)ev["traceId"] ??
                        "0123456789abcdef",
                    ["status"] = (string)ev["status"],
                    ["category"] = (string)ev["category"],
                    ["property"] = ev["property"],
                    ["valueKind"] = ev["valueKind"],
                    ["expected"] = ev["expected"],
                    ["observed"] = ev["observed"],
                    ["verified"] = ev["verified"],
                    ["explicit"] = ev["explicit"],
                    ["activityId"] = ev["activityId"],
                    ["stepId"] = ev["stepId"],
                    ["provenance"] = ev["provenance"],
                    ["aspect"] = ev["aspect"],
                    ["critical"] = ev["critical"]
                });
            }
            JObject diag = DiagnosticReport.Analyze(rows);
            string diagText = diag.ToString(Formatting.None);
            check(diagText.Contains("readback_verified") &&
                  diagText.Contains("plan_transition") &&
                  diagText.Contains("imperfection"),
                "lane: diagnostic export keeps new particles");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void SourceContracts(Action<bool, string> check)
    {
        string engine = ReadSource(
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        string extensions = ReadSource(
            "src/OMNIX.Core/Context/OfficeCapabilityExtensions.cs");
        string excelCaps = ReadSource(
            "src/OMNIX.Core/Context/OfficeCapabilityExcel.cs");
        string media = ReadSource(
            "src/OMNIX.Core/Context/OfficeCapabilityMedia.cs");
        string builder = ReadSource(
            "src/OMNIX.Core/Tools/ExcelTableBuilder.cs");
        string plan = ReadSource(
            "src/OMNIX.Core/Agent/ExecutionPlan.cs");
        string post = ReadSource(
            "src/OMNIX.Core/Agent/OfficePostconditions.cs");
        string chatView = ReadSource(
            "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string executor = ReadSource(
            "src/OMNIX.Core/Tools/ToolExecutor.cs");
        if (engine.Length == 0)
        {
            check(true, "lane: source contracts skipped (no repo)");
            return;
        }
        check(!engine.Contains("TryPageSetupCapability") &&
              engine.Contains("PageSetupGuard.Execute"),
            "lane: explicit engine PageSetup no warning-continue");
        check(extensions.Contains("PageSetupGuard.Execute") &&
              excelCaps.Contains("PageSetupGuard.Execute") &&
              media.Contains("PageSetupGuard.Execute"),
            "lane: extensions/excel/media PageSetup guarded");
        check(builder.Contains("CosmeticPageSetup") &&
              builder.Contains("false,"),
            "lane: builder cosmetic guard warning-continue");
        check(plan.Contains("\"page_setup\"") &&
              plan.Contains("compiled_native") &&
              plan.Contains("native_synthesized") &&
              plan.Contains("Ledger(step, \"submitted\"") &&
              plan.Contains("check_passed"),
            "lane: plan typed check + provenance + ledger");
        check((post.Contains("kind\"]==\"page_setup\"") ||
              post.Contains("\"page_setup\"")) &&
              chatView.Contains(
                  "\"S.Execution.Phase.Waiting\", UiLanguage);") &&
              !chatView.Contains("\" · Ctrl+C\"") &&
              executor.Contains(
                  "long activityId = _lastEmittedActivityId;") &&
              executor.Contains(
                  "_lastEmittedActivityId = activityId;"),
            "lane: native page_setup postcondition reader; header " +
            "only Waiting for model; heartbeat rendered id " +
            "reuses emitted activityId");
        string monitor = ReadSource(
            "src/OMNIX.Core/Logging/BugMonitor.cs");
        check(monitor.Contains("RestoreMergeWatermarksLocked(marks)") &&
              monitor.Contains("SnapshotMergeWatermarksLocked()") &&
              // 21:07: size-accounted one-pass trim replaced the
              // batch+critical-break loop (quadratic re-serialize).
              monitor.Contains("TrimRank") &&
              monitor.Contains("removedBytes") &&
              monitor.Contains("\"activityCorrelation\""),
            "lane: dropped-counter merge rolls back on write " +
            "failure; byte-cap size-accounted one-pass trim; " +
            "activity correlation in summary");
    }
}
