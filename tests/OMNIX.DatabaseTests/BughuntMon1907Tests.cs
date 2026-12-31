using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor lane 2026-12-23 19:07 + remaining 18:37 groups + dual
// monitor (Ali): shadow store, reconciliation, cross-restore.
internal static class BughuntMon1907Tests
{
    private static string FreshDir()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1907-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        BugMonitor.OverrideLogsDir = dir;
        Logger.HostName = "Excel";
        Logger.OfficeVersion = "16.0";
        return dir;
    }

    private static JObject Doc()
    {
        BugMonitor.FlushPending();
        ShadowMonitor.Flush();
        return JObject.Parse(File.ReadAllText(BugMonitor.BugFilePath));
    }

    private static JObject FindEvent(JObject doc, string operation)
    {
        JObject found = null;
        foreach (JToken token in (JArray)doc["events"])
        {
            var ev = token as JObject;
            if (ev != null && (string)ev["operation"] == operation)
                found = ev;
        }
        return found;
    }

    public static void Run(Action<bool, string> check)
    {
        // --- Negation segments (1837) ---
        check(RuntimeDiagnosticJournal.IsFailureStatus("failover_failed"),
            "mon1907: failover_failed is a failure");
        check(RuntimeDiagnosticJournal.IsFailureStatus("no_error_but_failed"),
            "mon1907: no_error_but_failed is a failure");
        check(!RuntimeDiagnosticJournal.IsFailureStatus("not_empty"),
            "mon1907: not_empty is not a failure");
        check(!RuntimeDiagnosticJournal.IsFailureStatus("error_free"),
            "mon1907: error_free is not a failure");
        check(!RuntimeDiagnosticJournal.IsFailureStatus("no_error"),
            "mon1907: no_error is not a failure");

        // --- Outcome token injection ---
        check(RuntimeDiagnosticJournal.OutcomeOf("success",
                "outcome=failure; outcome=success") == "failure",
            "mon1907: first outcome token wins, injection ignored");
        check(RuntimeDiagnosticJournal.OutcomeOf("completed",
                "note outcome=success") == "success",
            "mon1907: outcome token still parsed");

        // --- Host inference word boundary ---
        FreshDir();
        BugMonitor.RecordError("password_reset", "password reset failed",
            null, "", "");
        JObject doc = Doc();
        JObject ev = FindEvent(doc, "password_reset");
        check(ev != null && (string)ev["host"] != "Word",
            "mon1907: password does not infer Word host");

        // --- Dedupe beyond last-50 window ---
        FreshDir();
        BugMonitor.RecordStructured("error", "tool", "repeat_op",
            "failed", "boom", null, 0, null, "Excel", "16.0",
            "no-trace", true);
        for (int i = 0; i < 60; i++)
            BugMonitor.RecordStructured("warning", "tool", "filler_" + i,
                "failed", "filler " + i, null, 0, null, "Excel",
                "16.0", "no-trace", true);
        BugMonitor.RecordStructured("error", "tool", "repeat_op",
            "failed", "boom", null, 0, null, "Excel", "16.0",
            "no-trace", true);
        doc = Doc();
        int repeatEvents = 0;
        foreach (JToken t in (JArray)doc["events"])
            if ((string)((JObject)t)["operation"] == "repeat_op")
                repeatEvents++;
        check(repeatEvents == 1,
            "mon1907: dedupe scans whole doc, not last 50");

        // --- Future schema preserved whole (integration decision:
        // preserve-move + exact count + monitoring continues is
        // stronger than refusing forever; content byte-identical,
        // never corrupt, never silently overwritten) ---
        string dir = FreshDir();
        string future = "{\"schema\":99,\"events\":[{\"operation\":\"x\"}]}";
        File.WriteAllText(BugMonitor.BugFilePath, future);
        BugMonitor.RecordStructured("error", "tool", "after_future",
            "failed", "boom", null, 0, null, "Excel", "16.0",
            "no-trace", true);
        BugMonitor.FlushPending();
        string[] preservedFiles =
            Directory.GetFiles(dir, "*.future-schema-99-*");
        check(preservedFiles.Length == 1 &&
              File.ReadAllText(preservedFiles[0]) == future &&
              File.ReadAllText(BugMonitor.BugFilePath) != future,
            "mon1907: future-schema doc preserved byte-identical");
        check(Directory.GetFiles(dir, "*.corrupt-*").Length == 0,
            "mon1907: future schema not treated as corruption");

        // --- Wrong-typed fields do not poison persist ---
        dir = FreshDir();
        File.WriteAllText(BugMonitor.BugFilePath,
            "{\"schema\":1,\"events\":[42,{\"operation\":\"old\"," +
            "\"severity\":\"error\",\"tsUtc\":\"2026-01-01T00:00:00.000Z\"}]," +
            "\"droppedByReason\":\"junk\",\"droppedEvents\":\"junk\"}");
        BugMonitor.RecordStructured("error", "tool", "after_junk",
            "failed", "boom", null, 0, null, "Excel", "16.0",
            "no-trace", true);
        doc = Doc();
        check(FindEvent(doc, "after_junk") != null,
            "mon1907: wrong-typed doc fields sanitized, persist works");

        // --- Breadcrumbs: no self, no stacks, own trace only ---
        FreshDir();
        BugMonitor.RecordStructured("info", "tool", "step_a", "ok",
            "a", null, 0, null, "Excel", "16.0",
            "aaaaaaaaaaaaaaaa", true);
        BugMonitor.RecordStructured("info", "tool", "step_other", "ok",
            "other", null, 0, null, "Excel", "16.0",
            "bbbbbbbbbbbbbbbb", true);
        try { throw new InvalidOperationException("kaboom"); }
        catch (Exception ex)
        {
            BugMonitor.RecordStructured("error", "tool", "boom_op",
                "failed", "boom", null, 0, ex, "Excel", "16.0",
                "aaaaaaaaaaaaaaaa", true);
        }
        doc = Doc();
        ev = FindEvent(doc, "boom_op");
        var crumbs = ev == null ? null : ev["breadcrumbs"] as JArray;
        bool crumbOk = crumbs != null && crumbs.Count > 0;
        if (crumbs != null)
            foreach (JToken t in crumbs)
            {
                var c = (JObject)t;
                if ((string)c["operation"] == "boom_op" ||
                    (string)c["operation"] == "step_other" ||
                    c["stack"] != null)
                    crumbOk = false;
            }
        check(crumbOk,
            "mon1907: breadcrumbs exclude self/other-trace/stacks");

        // --- Structured fields errorCode/http/waitingFor + truncation flag ---
        FreshDir();
        BugMonitor.RecordStructured("warning", "provider", "slow_op",
            "timeout", "slow",
            "errorCode=MODEL_ERROR; http=504; waitingFor=first_token; " +
            new string('x', 1200),
            5, null, "Excel", "16.0", "no-trace", true);
        doc = Doc();
        ev = FindEvent(doc, "slow_op");
        check(ev != null && (string)ev["errorCode"] == "MODEL_ERROR" &&
              (long)ev["http"] == 504 &&
              (string)ev["waitingFor"] == "first_token",
            "mon1907: errorCode/http/waitingFor structured");
        check(ev != null && (bool?)ev["detailTruncated"] == true,
            "mon1907: non-rich detail truncation flagged");
        check(doc["summary"]["lastFailure"] != null &&
              doc["summary"]["lastFailure"]["repeatCount"] != null,
            "mon1907: lastFailure carries repeatCount");

        // --- Redaction gaps ---
        string redacted = LogRedactor.RedactForExport(
            "passphrase=hunter2secret otp=123456 pin: 4321 " +
            "code=987654 sessionData=abcdef123456 key=shortkey1 " +
            "host example.com/private/path?x=1 " +
            "unc \\\\server\\share\\folder\\secret.txt end");
        check(redacted.IndexOf("hunter2secret") < 0 &&
              redacted.IndexOf("123456") < 0 &&
              redacted.IndexOf("4321") < 0 &&
              redacted.IndexOf("987654") < 0 &&
              redacted.IndexOf("abcdef123456") < 0 &&
              redacted.IndexOf("shortkey1") < 0 &&
              redacted.IndexOf("example.com/private") < 0 &&
              redacted.IndexOf("secret.txt") < 0 &&
              redacted.IndexOf("folder") < 0,
            "mon1907: export redaction passphrase/otp/pin/code/" +
            "sessionData/key/schemeless/UNC");

        // Known-secret transforms + short secret
        LogRedactor.ClearKnownSecretsForTests();
        string secret = "sk-l" + "ive-TransformSecret99";
        LogRedactor.RegisterKnownSecret(secret);
        string b64 = Convert.ToBase64String(
            Encoding.UTF8.GetBytes(secret));
        string hex = "";
        foreach (byte b in Encoding.UTF8.GetBytes(secret))
            hex += b.ToString("x2");
        string transformed = LogRedactor.RedactForExport(
            "a " + b64 + " b " + hex + " c " +
            Uri.EscapeDataString(Uri.EscapeDataString(secret)));
        check(transformed.IndexOf(b64) < 0 &&
              transformed.IndexOf(hex) < 0,
            "mon1907: known secret base64/hex/double-encode redacted");
        LogRedactor.RegisterKnownSecret("Ab3x9");
        check(LogRedactor.RedactForExport("the code Ab3x9 here")
                .IndexOf("Ab3x9") < 0,
            "mon1907: short known secret redacted");
        LogRedactor.ClearKnownSecretsForTests();

        // --- Audit: version, skill version, skipped, cap, table FP ---
        var findings = new List<JObject>();
        BugMonitorAudit.AuditVersion(findings);
        bool versionWarn = false;
        foreach (JObject f in findings)
            if ((string)f["checkId"] == "version.assembly_mismatch")
                versionWarn = true;
        // Test assembly version may not be 0.3; the check is that a
        // 0.3 assembly would not warn — pinned by evidence expected.
        check(!versionWarn ||
              ((string)findings[0]["evidence"]["expected"]) == "0.3",
            "mon1907: audit version expects v0.3 (not inverted)");
        findings = new List<JObject>();
        BugMonitorAudit.AuditTable(
            new List<string> { "Name", "Name" },
            new List<string> { "=\"SUM(A1)\"", "=SUM(B1:B2)" },
            findings);
        bool totalOk = true, headerLeak = false;
        foreach (JObject f in findings)
        {
            if ((string)f["checkId"] == "table.no_total_formula")
                totalOk = false;
            if (f["evidence"] != null &&
                f["evidence"].ToString().IndexOf("SUM") >= 0)
                headerLeak = true;
        }
        check(totalOk && !headerLeak,
            "mon1907: table audit literal-aware, evidence hashed");
        findings = new List<JObject>();
        for (int i = 0; i < BugMonitorAudit.MaxFindings + 50; i++)
            BugMonitorAudit.Add(findings, "info", "x", "x.y" + i,
                "t", "t", BugMonitorAudit.Evidence("i", i), "f", "f");
        check(findings.Count <= BugMonitorAudit.MaxFindings + 1,
            "mon1907: audit findings bounded + counted");
        FreshDir();
        JObject audit = BugMonitorAudit.Audit(null, null, null, null,
            null, null);
        check(audit["checksSkipped"] != null &&
              ((JArray)audit["checksSkipped"]).Count == 3 &&
              (string)audit["overall"] != "pass",
            "mon1907: skipped audit areas cannot pass");

        // --- DiagnosticReport: mode=full, no-trace split, parallel ---
        var rows = new List<JObject>
        {
            new JObject { ["event"]="request_start",
                ["traceId"]="0123456789abcdef", ["status"]="start",
                ["mode"]="full", ["category"]="database" },
            new JObject { ["event"]="tool_execute_start",
                ["traceId"]="0123456789abcdef", ["status"]="start",
                ["tool"]="write_cells" },
            new JObject { ["event"]="tool_execute_start",
                ["traceId"]="0123456789abcdef", ["status"]="start",
                ["tool"]="write_cells" },
            new JObject { ["event"]="tool_execute_end",
                ["traceId"]="0123456789abcdef", ["status"]="success",
                ["tool"]="write_cells" },
            new JObject { ["event"]="request_complete",
                ["traceId"]="0123456789abcdef", ["status"]="success" },
            new JObject { ["event"]="ui_click",
                ["traceId"]="no-trace", ["status"]="shown" },
            new JObject { ["event"]="ui_click",
                ["traceId"]="no-trace", ["status"]="shown" },
        };
        JObject report = DiagnosticReport.Analyze(rows);
        var requests = (JArray)report["requests"];
        bool modeKept = requests.Count > 0 &&
            ((JArray)requests[0]["timeline"]).Count > 0 &&
            (string)((JObject)((JArray)requests[0]["timeline"])[0])
                ["mode"] == "full";
        check(modeKept, "mon1907: DiagnosticReport keeps mode=full");
        check(requests.Count == 3,
            "mon1907: no-trace events not merged into one request");
        bool stageFinding = false;
        foreach (JToken r in requests)
            foreach (JToken f in (JArray)((JObject)r)["findings"])
                if ((string)((JObject)f)["code"] ==
                    "stage_without_end_event")
                    stageFinding = true;
        check(stageFinding,
            "mon1907: parallel stage start not overwritten");

        // --- Diagnosis precedence + no double count ---
        var diag = MonitorIntelligence.Diagnose("tool", "write_cells",
            "success", "outcome=failure; formula error");
        check(diag.RootCause != "verified_success",
            "mon1907: diagnosis failure not masked by success status");
        FreshDir();
        MonitorIntelligence.RecordDiagnosis("tool", "write_cells",
            "failed", "formula error", "Excel", "16.0");
        doc = Doc();
        check((int)doc["summary"]["failureCount"] == 0,
            "mon1907: diagnosis does not double-count failure");

        // --- PageSetup rollback untouched + target/duration ---
        FreshDir();
        var values = new Dictionary<string, object>
            { { "A", 1 }, { "B", 2 } };
        var specs = new List<PageSetupSpec>
        {
            new PageSetupSpec("A", PageSetupValue.Int, 10,
                () => values["A"], v => values["A"] = v)
                { Target = "Sheet1" },
            new PageSetupSpec("B", PageSetupValue.Int, 20,
                () => values["B"],
                v => { throw new InvalidOperationException("no"); })
                { Target = "Sheet1" },
        };
        bool threw = false;
        try
        {
            PageSetupGuard.Execute("page_setup", "apply", "Sheet1",
                "", "page.setup", true, specs);
        }
        catch { threw = true; }
        check(threw && (int)values["A"] == 1,
            "mon1907: pagesetup applied spec rolled back");
        doc = Doc();
        bool targetSeen = false, durationSeen = false;
        foreach (JToken t in (JArray)doc["events"])
        {
            string detail = (string)((JObject)t)["detail"] ?? "";
            if (detail.IndexOf("target=Sheet1") >= 0) targetSeen = true;
            if (detail.IndexOf("stepMs=") >= 0) durationSeen = true;
        }
        check(targetSeen && durationSeen,
            "mon1907: pagesetup target + duration evidence");

        // --- Logger severity + single root ---
        dir = FreshDir();
        check(Logger.LogsDir == BugMonitor.LogsDir,
            "mon1907: Logger/BugMonitor single log root");
        Logger.Ui("pane failed badly");
        doc = Doc();
        ev = FindEvent(doc, "ui_log");
        check(ev != null && (string)ev["severity"] == "warning",
            "mon1907: Logger.Ui failure is warning, not info");

        // --- LogFileWriter partial append no duplication ---
        dir = FreshDir();
        string logPath = Path.Combine(dir, "partial.log");
        int attempts = 0;
        bool ok = LogFileWriter.TryAppend(logPath, "hello-line\n",
            (path, text) =>
            {
                attempts++;
                File.AppendAllText(path, text);
                if (attempts == 1) throw new IOException("flush");
                return true;
            });
        string content = File.Exists(logPath)
            ? File.ReadAllText(logPath) : "";
        check(ok && content == "hello-line\n",
            "mon1907: partial append retry does not duplicate");

        // ================= Dual monitor =================
        dir = FreshDir();
        LogRedactor.ClearKnownSecretsForTests();
        LogRedactor.RegisterKnownSecret("sk-live-ShadowSecret42");
        BugMonitor.RecordStructured("error", "tool", "dual_op",
            "failed", "boom sk-live-ShadowSecret42", null, 0, null,
            "Excel", "16.0", "no-trace", true);
        BugMonitor.FlushPending();
        ShadowMonitor.Flush();
        check(File.Exists(ShadowMonitor.ShadowFilePath) &&
              File.Exists(ShadowMonitor.ShadowJournalPath),
            "dual: shadow storage + journal written");
        string shadowText = File.ReadAllText(
            ShadowMonitor.ShadowFilePath);
        string primaryText = File.ReadAllText(BugMonitor.BugFilePath);
        check(shadowText.IndexOf("ShadowSecret42") < 0 &&
              primaryText.IndexOf("ShadowSecret42") < 0,
            "dual: secrets redacted in both stores");
        LogRedactor.ClearKnownSecretsForTests();
        JObject export = BugMonitor.BuildSendableReport();
        check(export["shadowMonitor"] != null &&
              export["monitorReconciliation"] != null &&
              (bool)export["shadowMonitor"]["present"],
            "dual: export includes shadow + reconciliation");
        int primaryFailures = (int)export["monitor"]["summary"]
            ["failureCount"];
        check(primaryFailures == 1,
            "dual: no double-count in primary summary");

        // Divergence detection: tamper shadow with extra event.
        JObject shadowDoc = JObject.Parse(shadowText);
        ((JArray)shadowDoc["events"]).Add(new JObject
        {
            ["operation"] = "ghost_op", ["severity"] = "error",
            ["outcome"] = "failure", ["fingerprint"] = "ghostfp123"
        });
        File.WriteAllText(ShadowMonitor.ShadowFilePath,
            shadowDoc.ToString());
        JObject recon = ShadowMonitor.Reconcile(Doc());
        check((bool)recon["diverged"],
            "dual: divergence detected with evidence");
        BugMonitor.FlushPending();
        doc = Doc();
        check(FindEvent(doc, "monitor_divergence") != null,
            "dual: divergence recorded as bug in primary");

        // Kill primary -> restore from shadow.
        dir = FreshDir();
        BugMonitor.RecordStructured("error", "tool", "survivor_op",
            "failed", "boom", null, 0, null, "Excel", "16.0",
            "no-trace", true);
        BugMonitor.FlushPending();
        ShadowMonitor.Flush();
        File.Delete(BugMonitor.BugFilePath);
        check(ShadowMonitor.ReconcileAndRepair() &&
              File.Exists(BugMonitor.BugFilePath),
            "dual: killed primary restored from shadow");
        doc = Doc();
        check(FindEvent(doc, "survivor_op") != null,
            "dual: restored history present in primary");

        // Corrupt shadow -> reseed from primary.
        File.WriteAllText(ShadowMonitor.ShadowFilePath, "{corrupt");
        check(ShadowMonitor.ReconcileAndRepair(),
            "dual: corrupt shadow repaired");
        JObject shadowAfter = ShadowMonitor.ReadDocument(false);
        check(shadowAfter != null &&
              ((JArray)shadowAfter["events"]).Count > 0,
            "dual: shadow reseeded from primary, history kept");

        // Kill shadow -> reseed.
        File.Delete(ShadowMonitor.ShadowFilePath);
        ShadowMonitor.ReconcileAndRepair();
        check(File.Exists(ShadowMonitor.ShadowFilePath),
            "dual: killed shadow reseeded from primary");
    }
}
