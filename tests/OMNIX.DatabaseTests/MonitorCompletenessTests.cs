using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Context;
using OMNIX.Core.Logging;

// Lane D monitor completeness (Ali real-Excel evidence: prompt/
// response missed except char counts, no formula text, no
// expected/actual in verification, 5,531 events dropped in one
// build). One complete monitor (BugMonitor + build spool);
// shadow/dual are witnesses only. See
// docs/MONITOR-COMPLETENESS.md.
internal static class MonitorCompletenessTests
{
    private sealed class FakeHost : IPlanVerificationHost
    {
        public string Failure;
        public string CheckPostcondition(JObject check)
        {
            return Failure;
        }
    }

    private static string FreshDir()
    {
        string root = Path.Combine(Path.GetTempPath(),
            "omnix-moncomplete-" +
            Guid.NewGuid().ToString("N"));
        string logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(logs);
        Logger.OverrideBaseDir = root;
        BugMonitor.OverrideLogsDir = logs;
        Logger.HostName = "Excel";
        Logger.OfficeVersion = "16.0";
        return logs;
    }

    private static JObject Doc()
    {
        BugMonitor.FlushPending();
        return JObject.Parse(
            File.ReadAllText(BugMonitor.BugFilePath));
    }

    private static JObject FindEvent(JObject doc,
        string operation)
    {
        JObject found = null;
        foreach (JToken token in (JArray)doc["events"])
        {
            var ev = token as JObject;
            if (ev != null &&
                (string)ev["operation"] == operation)
                found = ev;
        }
        return found;
    }

    private static int CountEvents(JObject doc,
        string operation)
    {
        int n = 0;
        foreach (JToken token in (JArray)doc["events"])
        {
            var ev = token as JObject;
            if (ev != null &&
                (string)ev["operation"] == operation)
                n++;
        }
        return n;
    }

    private static string ReadIfExists(string path)
    {
        return File.Exists(path)
            ? File.ReadAllText(path) : "";
    }

    private static string Source(params string[] parts)
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int up = 0; up < 6; up++)
        {
            string path = cwd;
            foreach (string part in parts)
                path = Path.Combine(path, part);
            if (File.Exists(path))
                return File.ReadAllText(path);
            cwd = Path.GetDirectoryName(cwd);
            if (cwd == null) break;
        }
        return "";
    }

    public static void Run(Action<bool, string> check)
    {
        // Restore the Logger root found on entry: FreshDir
        // points OverrideBaseDir at this lane's temp root,
        // and leaking it split Logger.LogsDir from
        // BugMonitor.LogsDir for every later group in the
        // shard (mon1907 single log root, shard 3).
        string oldBase = Logger.OverrideBaseDir;
        string secret = "can" + "ary-laned-456";
        string logs = FreshDir();
        string trace1 = RuntimeDiagnosticJournal.BeginRequest(
            "Excel", true, 10, 0, false);
        using (BugMonitor.BeginBuildSession("test_build"))
        {
            check(BugMonitor.InBuildSession &&
                  BugMonitor.EffectiveMaxEvents ==
                      BugMonitor.BuildSessionMaxEvents &&
                  BugMonitor.EffectiveMaxBreadcrumbs ==
                      BugMonitor.BuildSessionMaxBreadcrumbs,
                "laned: build session raises caps");

            // Full prompt (>32k chat cap) + response, secret
            // inside must never reach any store.
            string prompt = "[system]\nBuild a shop database. " +
                new string('p', 40000) +
                "\n[current user]\napi_" + "key=" + secret +
                " PROMPT-TAIL-MARKER";
            RuntimeDiagnosticJournal.PromptText(prompt,
                "round=1;databaseBuild=True");
            RuntimeDiagnosticJournal.ResponseText(
                "I will build it. RESPONSE-MARKER " +
                "api_" + "key=" + secret,
                "round=1;finish=stop;toolCalls=1");
            RuntimeDiagnosticJournal.FormulaWritten(
                "=SUM(Sales!F2:F100)",
                "stage=db-total;sheet=Summary;address=B2;" +
                "occurrences=1");
            RuntimeDiagnosticJournal.ActionResult(
                "insert_formula", "success",
                "insert_formula {\"sheet\":\"Summary\"," +
                "\"address\":\"B2\",\"formula\":" +
                "\"=SUM(Sales!F2:F100)\"}",
                "success=True;appliedWrites=1;" +
                "verifiedWrites=1",
                "hostAction=true");
            RuntimeDiagnosticJournal.VerificationCheck(
                false,
                "{\"kind\":\"formula\",\"sheet\":\"Summary\"," +
                "\"address\":\"B2\",\"formula\":" +
                "\"=SUM(Sales!F2:F100)\",\"value\":42}",
                "formula==SUM(Sales!F2:F100);value=0",
                "checkKind=formula;sheet=Summary;" +
                "address=B2;source=excel_readback");

            // Spool is live before any flush/export.
            string spoolLive = ReadIfExists(
                BugMonitor.SpoolPath);
            check(spoolLive.Contains("PROMPT-TAIL-MARKER") &&
                  spoolLive.Contains("RESPONSE-MARKER") &&
                  spoolLive.Contains("=SUM(Sales!F2:F100)") &&
                  spoolLive.Contains("expectedText") &&
                  spoolLive.Contains("actualText") &&
                  !spoolLive.Contains(secret),
                "laned: spool live with prompt/response/" +
                "formula/expected/actual, secret redacted");
            check(BugMonitor.SpooledEventCount >= 5 &&
                  BugMonitor.SpoolFailureCount == 0,
                "laned: spool counts recorded, no failures");
        }
        check(!BugMonitor.InBuildSession,
            "laned: build session ends");

        JObject doc = Doc();
        JObject promptEv = FindEvent(doc, "prompt_text");
        check(promptEv != null &&
              ((string)promptEv["promptText"]).Contains(
                  "PROMPT-TAIL-MARKER") &&
              ((string)promptEv["promptText"]).Length > 32000 &&
              !(bool)promptEv["truncated"],
            "laned: full prompt text recorded past 32k");
        JObject responseEv = FindEvent(doc, "response_text");
        check(responseEv != null &&
              ((string)responseEv["responseText"]).Contains(
                  "RESPONSE-MARKER"),
            "laned: full model response recorded");
        JObject formulaEv = FindEvent(doc, "formula_written");
        check(formulaEv != null &&
              (string)formulaEv["formulaText"] ==
                  "=SUM(Sales!F2:F100)" &&
              (string)formulaEv["sheet"] == "Summary" &&
              (string)formulaEv["address"] == "B2",
            "laned: formula text written recorded");
        JObject actionEv = FindEvent(doc, "action_result");
        check(actionEv != null &&
              ((string)actionEv["expectedText"]).Contains(
                  "insert_formula") &&
              ((string)actionEv["actualText"]).Contains(
                  "verifiedWrites=1"),
            "laned: action expected/actual recorded");
        JObject verifyEv =
            FindEvent(doc, "verification_check");
        check(verifyEv != null &&
              ((string)verifyEv["expectedText"]).Contains(
                  "\"value\":42") &&
              ((string)verifyEv["actualText"]).Contains(
                  "value=0") &&
              (string)verifyEv["status"] == "failed",
            "laned: verification expected vs actual recorded");

        string docText = File.ReadAllText(
            BugMonitor.BugFilePath);
        string journalText = ReadIfExists(Path.Combine(
            logs, "runtime-events.jsonl"));
        string shadowText = ReadIfExists(
            ShadowMonitor.ShadowFilePath);
        string dualText = ReadIfExists(
            DualMonitor.SecondPath);
        check(!docText.Contains(secret) &&
              !journalText.Contains(secret) &&
              !shadowText.Contains(secret) &&
              !dualText.Contains(secret) &&
              docText.Contains("<redacted>"),
            "laned: secret redacted in doc/journal/shadow/dual");
        check(shadowText.Contains("PROMPT-TAIL-MARKER"),
            "laned: shadow witness flushed at build end, " +
            "prompt not cut at 32768");
        check(dualText.Length > 0 &&
              !dualText.Contains("PROMPT-TAIL-MARKER") &&
              !dualText.Contains("=SUM(Sales!F2:F100)"),
            "laned: dual witness is identity-only " +
            "(decision evidence)");

        // Sendable report carries the spool whole.
        JObject report = BugMonitor.BuildSendableReport();
        string reportText = report.ToString();
        check(report["monitorSpool"] is JArray &&
              ((JArray)report["monitorSpool"]).Count >= 5 &&
              reportText.Contains("PROMPT-TAIL-MARKER") &&
              !reportText.Contains(secret),
            "laned: export includes spool, redacted");
        // Terminate each request this lane begins: a live
        // trace left current is restored as the enclosing
        // request of the next group's Begin, so its
        // duplicate-terminal calls completed/abandoned this
        // lane's leftovers instead (mon1337, shard 3).
        RuntimeDiagnosticJournal.CompleteRequest(
            trace1, "success", 1, 0, true);

        // No dropping during a build: past the historical
        // breadcrumb (3000) and deferred-info (1024) caps.
        FreshDir();
        string trace2 = RuntimeDiagnosticJournal.BeginRequest(
            "Excel", true, 10, 0, false);
        const int flood = 3500;
        using (BugMonitor.BeginBuildSession("flood_build"))
        {
            for (int i = 0; i < flood; i++)
                BugMonitor.RecordStructured("info", "stage",
                    "flood_stage_" + i, "recorded",
                    "stage " + i, "stage=" + i, 0, null,
                    "Excel", "16.0", "trace-flood", true);
            string spool = ReadIfExists(BugMonitor.SpoolPath);
            int spoolLines = 0;
            foreach (string line in spool.Split('\n'))
                if (line.Contains("flood_stage_"))
                    spoolLines++;
            check(spoolLines == flood,
                "laned: every build event spooled live " +
                "(" + spoolLines + "/" + flood + ")");
            check(BugMonitor.DroppedBreadcrumbCount == 0 &&
                  BugMonitor.DroppedDeferredInfoCount == 0 &&
                  BugMonitor.DroppedPendingBatchCount == 0,
                "laned: no breadcrumb/deferred/pending drops " +
                "during build");
            check(BugMonitor.BreadcrumbSnapshot(
                      BugMonitor.BuildSessionMaxBreadcrumbs)
                      .Count >= flood,
                "laned: breadcrumbs kept past 3000 cap");
        }
        JObject floodDoc = Doc();
        check(((JArray)floodDoc["events"]).Count >= flood,
            "laned: build events kept past 5000/1024 caps " +
            "in document");
        check(ShadowMonitor.DroppedQueuedCount == 0,
            "laned: shadow queue does not drop during build");
        RuntimeDiagnosticJournal.CompleteRequest(
            trace2, "success", 1, 0, true);

        // Verification through ExecutionPlan: expected from the
        // check, actual from the host, deduped repeats, changed
        // actual emits again.
        FreshDir();
        string trace3 = RuntimeDiagnosticJournal.BeginRequest(
            "Excel", true, 10, 0, false);
        var plan = new ExecutionPlan();
        plan.Begin("build shop", true);
        var steps = new JArray(new JObject
        {
            ["id"] = "db-total",
            ["tool"] = "insert_formula",
            ["args"] = new JObject
            {
                ["sheet"] = "Summary",
                ["address"] = "B2",
                ["formula"] = "=SUM(Sales!F2:F100)"
            },
            ["checks"] = new JArray(new JObject
            {
                ["kind"] = "formula",
                ["sheet"] = "Summary",
                ["address"] = "B2",
                ["formula"] = "=SUM(Sales!F2:F100)",
                ["value"] = 42
            })
        });
        plan.SubmitCompiled(steps, HostType.Excel, null);
        plan.WaiveStep("db-total");
        var host = new FakeHost
        {
            Failure = "Computed value/type differs"
        };
        plan.VerifyAll(host);
        plan.VerifyAll(host);
        JObject verifyDoc = Doc();
        check(CountEvents(verifyDoc,
                  "verification_check") == 1,
            "laned: identical verification repeats deduped");
        JObject planVerify =
            FindEvent(verifyDoc, "verification_check");
        check(planVerify != null &&
              ((string)planVerify["expectedText"]).Contains(
                  "=SUM(Sales!F2:F100)") &&
              ((string)planVerify["actualText"]).Contains(
                  "Computed value/type differs"),
            "laned: plan verification expected/actual");
        host.Failure = null;
        plan.VerifyAll(host);
        verifyDoc = Doc();
        check(CountEvents(verifyDoc,
                  "verification_check") == 2,
            "laned: changed verification actual emits again");
        RuntimeDiagnosticJournal.CompleteRequest(
            trace3, "success", 1, 0, true);

        // Wiring contracts (gateway/tool executor/COM readback
        // are not compiled into this pure-logic assembly).
        string gateway = Source("src", "OMNIX.Core",
            "AiGateway", "AiGateway.cs");
        check(gateway.Contains("RecordPromptText(req") &&
              gateway.Contains("RecordResponseText(") &&
              gateway.Contains("BeginBuildSession(") &&
              gateway.Contains("MonitorFullChatTextEnabled"),
            "laned: gateway prompt/response/build-session wired");
        string executor = Source("src", "OMNIX.Core",
            "Tools", "ToolExecutor.cs");
        check(executor.Contains("RecordActionResult(call") &&
              executor.Contains("RecordFormulas(stage.Args") &&
              executor.Contains(
                  "BeginBuildSession(\n                " +
                  "\"build_database\")"),
            "laned: executor action/formula/build-session wired");
        string post = Source("src", "OMNIX.Core", "Agent",
            "OfficePostconditions.cs");
        check(post.Contains("RecordReadback(c,valueOk") &&
              post.Contains("actualFormula") &&
              post.Contains("source=excel_readback"),
            "laned: Excel readback expected/actual wired");
        string decision = Source("docs",
            "MONITOR-COMPLETENESS.md");
        check(decision.Contains("One complete monitor") &&
              decision.Contains("identity-only") &&
              decision.Contains("5,531"),
            "laned: one-vs-two decision documented with evidence");
        Logger.OverrideBaseDir = oldBase;
    }
}
