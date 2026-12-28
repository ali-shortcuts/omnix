using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor-lane bug hunt 2026-12-24 13:07 Kabul.
internal static class BughuntMon1307Tests
{
    public static void Run(Action<bool, string> check)
    {
        AmbiguousNegations(check);
        UnsuccessfulStatus(check);
        VerifiedForms(check);
        HostHyphenForms(check);
        InferUndo(check);
        RedactorSchemeForms(check);
        RedactorMultiwordPwd(check);
        RedactorArrayAndForm(check);
        JsonCodeKeys(check);
        JsonWhitespaceKeysAndDates(check);
        CategoryCaseForms(check);
        PageSetupKindForms(check);
        IntelligenceCounts(check);
        IntelligenceTraps(check);
        DiagnosticCanon(check);
        DualDateLikeField(check);
    }

    private static void AmbiguousNegations(Action<bool, string> check)
    {
        // "unambiguous"/"disambiguated" contain "ambiguous":
        // clean outcomes recorded ambiguous (and, via
        // IsFailureStatus, as failures).
        check(!RuntimeDiagnosticJournal.IsAmbiguousStatus(
                "unambiguous"),
            "mon1307 ambig: unambiguous is not ambiguous");
        check(!RuntimeDiagnosticJournal.IsAmbiguousStatus(
                "disambiguated"),
            "mon1307 ambig: disambiguated is not ambiguous");
        check(!RuntimeDiagnosticJournal.IsFailureStatus(
                "unambiguous"),
            "mon1307 ambig: unambiguous is not failure");
        check(RuntimeDiagnosticJournal.IsAmbiguousStatus(
                "outcome_ambiguous") &&
              RuntimeDiagnosticJournal.IsAmbiguousStatus(
                "unverified"),
            "mon1307 ambig: real ambiguous still ambiguous");
    }

    private static void UnsuccessfulStatus(Action<bool, string> check)
    {
        // "unsuccessful" matched no failure marker and no
        // success status: recorded outcome=other, invisible
        // to failureCount/lastFailure.
        check(RuntimeDiagnosticJournal.IsFailureStatus(
                "unsuccessful"),
            "mon1307 status: unsuccessful is failure");
        check(RuntimeDiagnosticJournal.OutcomeOf(
                "unsuccessful", null) == "failure",
            "mon1307 status: unsuccessful outcome failure");
        check(RuntimeDiagnosticJournal.OutcomeOf(
                "success", null) == "success",
            "mon1307 status: success still success");
    }

    private static void VerifiedForms(Action<bool, string> check)
    {
        // verified=0 / verified=no are the same unverified
        // signal as verified=false but folded into success.
        check(RuntimeDiagnosticJournal.OutcomeOf("success",
                "outcome=success; verified=0") == "ambiguous",
            "mon1307 outcome: verified=0 is ambiguous");
        check(RuntimeDiagnosticJournal.OutcomeOf("success",
                "outcome=success; verified=no") == "ambiguous",
            "mon1307 outcome: verified=no is ambiguous");
        check(RuntimeDiagnosticJournal.OutcomeOf("success",
                "outcome=success; verified=1") == "success",
            "mon1307 outcome: verified=1 stays success");
    }

    private static void HostHyphenForms(Action<bool, string> check)
    {
        // "ms-word"/"microsoft_word" hosts split byHost
        // beside the canonical Word bucket.
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1307-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            Logger.HostName = "Excel";
            check(BugMonitor.RecordEvent("error", "tool",
                    "mon1307_host_probe", "host probe", null,
                    "ms-word", "16.0", "trace-mon1307", true),
                "mon1307 host: ms-word event recorded");
            check(BugMonitor.RecordEvent("error", "tool",
                    "mon1307_host_probe2", "host probe 2", null,
                    "microsoft_word", "16.0", "trace-mon1307",
                    true),
                "mon1307 host: microsoft_word event recorded");
            JObject doc = JObject.Parse(
                File.ReadAllText(BugMonitor.BugFilePath));
            int wordHosts = 0;
            foreach (JToken token in (JArray)doc["events"])
            {
                var ev = token as JObject;
                if (ev == null) continue;
                string op = (string)ev["operation"] ?? "";
                if (op.StartsWith("mon1307_host_probe") &&
                    (string)ev["host"] == "Word")
                    wordHosts++;
            }
            check(wordHosts == 2,
                "mon1307 host: hyphen/underscore forms canonical");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void InferUndo(Action<bool, string> check)
    {
        // Journal CategoryOf emits "undo" but InferCategory
        // buried UndoManager/redo sources in "general".
        check(BugMonitor.InferCategory("UndoManager",
                "undo restore failed", null) == "undo",
            "mon1307 infer: undo manager is undo");
        check(BugMonitor.InferCategory("ChangeJournal",
                "change journal rollback failed", null) == "undo",
            "mon1307 infer: change journal is undo");
    }

    private static void RedactorSchemeForms(
        Action<bool, string> check)
    {
        // Uppercase scheme and protocol-relative URLs leaked
        // query secrets: patterns required lowercase scheme://.
        check(!LogRedactor.Redact(
                "HTTPS://api.example.com/v1?code=AbCd1234EfGh")
                .Contains("AbCd1234"),
            "mon1307 redact: uppercase scheme query");
        check(!LogRedactor.Redact(
                "//api.example.com/v1?code=AbCd1234EfGh")
                .Contains("AbCd1234"),
            "mon1307 redact: protocol-relative query");
        check(!LogRedactor.Redact(
                "//api.example.com/cb#code=AbCd1234EfGh")
                .Contains("AbCd1234"),
            "mon1307 redact: protocol-relative fragment");
    }

    private static void RedactorMultiwordPwd(
        Action<bool, string> check)
    {
        // Pwd=/Pass= multi-word connection-string values:
        // only the first word was redacted, the rest leaked.
        string pwd = LogRedactor.Redact(
            "Server=db;Pwd=" + "correct horse battery;");
        check(!pwd.Contains("horse") && !pwd.Contains("battery"),
            "mon1307 redact: Pwd multiword whole");
        string pass = LogRedactor.Redact(
            "Server=db;Pass=correct horse battery;");
        check(!pass.Contains("horse") &&
              !pass.Contains("battery"),
            "mon1307 redact: Pass multiword whole");
    }

    private static void RedactorArrayAndForm(
        Action<bool, string> check)
    {
        // JSON array secret values and HTML password form
        // fields leaked past the scalar assignment patterns.
        string arr = LogRedactor.Redact(
            "\"api_key\": [\"AbCd1234EfGh\", \"IjKl5678MnOp\"]");
        check(!arr.Contains("AbCd1234") &&
              !arr.Contains("IjKl5678"),
            "mon1307 redact: JSON array secret values");
        string form = LogRedactor.Redact(
            "<input type=\"password\" name=\"password\" " +
            "value=\"hunter2xyz\">");
        check(!form.Contains("hunter2xyz"),
            "mon1307 redact: HTML password field value");
        string form2 = LogRedactor.Redact(
            "<input value='hunter2xyz' name='api_key'>");
        check(!form2.Contains("hunter2xyz"),
            "mon1307 redact: HTML value before name");
    }

    private static void JsonCodeKeys(Action<bool, string> check)
    {
        // mfaCode/twoFactorCode/securityCode/accessCode
        // structured values passed through unchanged.
        long seqNum = 730000000L +
            (DateTime.UtcNow.Ticks % 90000000L);
        Logger.RuntimeEventJson(
            "{\"seq\":" + seqNum +
            ",\"mfaCode\":\"AbCd1234\"," +
            "\"twoFactorCode\":\"EfGh5678\"," +
            "\"securityCode\":\"IjKl9012\"," +
            "\"accessCode\":\"MnOp3456\"}");
        string found = null;
        foreach (string line in File.ReadAllLines(Path.Combine(
            Logger.LogsDir, "runtime-events.jsonl")))
            if (line.Contains(seqNum.ToString())) found = line;
        check(found != null && !found.Contains("AbCd1234") &&
              !found.Contains("EfGh5678") &&
              !found.Contains("IjKl9012") &&
              !found.Contains("MnOp3456"),
            "mon1307 json: mfa/twofactor/security/access codes");
    }

    private static void JsonWhitespaceKeysAndDates(
        Action<bool, string> check)
    {
        // Whitespace inside a JSON credential key ("token\n",
        // "api\tkey") defeated compact/segment matching and
        // leaked the value; date-shaped strings were rewritten
        // by JToken.Parse date conversion.
        long seqNum = 740000000L +
            (DateTime.UtcNow.Ticks % 90000000L);
        Logger.RuntimeEventJson(
            "{\"seq\":" + seqNum +
            ",\"token\\n\":\"hunter2xyz\"," +
            "\"api\\tkey\":\"hunter2xyz\"," +
            "\"chatText\":\"2026-12-24\"}");
        string found = null;
        foreach (string line in File.ReadAllLines(Path.Combine(
            Logger.LogsDir, "runtime-events.jsonl")))
            if (line.Contains(seqNum.ToString())) found = line;
        check(found != null && !found.Contains("hunter2xyz"),
            "mon1307 json: whitespace credential keys redacted");
        check(found != null &&
              found.Contains("\"2026-12-24\""),
            "mon1307 json: date string round-trips unchanged");
    }

    private static void CategoryCaseForms(
        Action<bool, string> check)
    {
        // CategoryOf/critical never lowercased: case-variant
        // event names split category counts and lost the
        // critical flag.
        check(RuntimeDiagnosticJournal.CategoryOf(
                "Provider_Call") == "provider",
            "mon1307 category: Provider_Call is provider");
        check(RuntimeDiagnosticJournal.CategoryOf(
                "DATABASE_STAGE") == "stage",
            "mon1307 category: DATABASE_STAGE is stage");
        var o = new JObject
        {
            ["event"] = "DATABASE_STAGE",
            ["status"] = "success"
        };
        RuntimeDiagnosticJournal.AddStructuredFields(
            o, null, null);
        check(o["critical"] != null &&
              (bool)o["critical"],
            "mon1307 category: uppercase event still critical");
    }

    private static void PageSetupKindForms(
        Action<bool, string> check)
    {
        // Kind "Text"/"text " fell to default and Format
        // returned full header text (document content) into
        // the bug file; Matches lost trailing-mark trim.
        string formatted = PageSetupValue.Format(
            "Customer secret header", "Text");
        check(!formatted.Contains("secret") &&
              formatted.StartsWith("chars:"),
            "mon1307 pagesetup: Text kind length only");
        check(PageSetupValue.Matches("a", "a\r", "Text", 0),
            "mon1307 pagesetup: Text kind trims marks");
        check(!PageSetupValue.Format(
                "Customer secret header", " text ")
                .Contains("secret"),
            "mon1307 pagesetup: padded kind length only");
    }

    private static string Diagnose(string status, string detail)
    {
        return MonitorIntelligence.Diagnose(
            "tool", "write", status, detail).RootCause;
    }

    private static void IntelligenceCounts(
        Action<bool, string> check)
    {
        // Fractional/colon/signed/fa-digit counts misread:
        // errorRate=0.5% matched the zero prefix and folded
        // into verified_success; failureCount=0 poisoned it.
        check(Diagnose("success", "errorRate=0.5%") !=
                "verified_success",
            "mon1307 intel: fractional error rate not success");
        check(Diagnose("success", "failedWrites=0.0001") ==
                "ambiguous_outcome",
            "mon1307 intel: fractional failedWrites ambiguous");
        check(Diagnose("success", "failureCount=0") ==
                "verified_success",
            "mon1307 intel: failureCount=0 clean");
        check(Diagnose("success", "error_count=0") ==
                "verified_success",
            "mon1307 intel: error_count=0 clean");
        check(Diagnose("success", "failedWrites: 2") ==
                "ambiguous_outcome",
            "mon1307 intel: colon failedWrites ambiguous");
        check(Diagnose("success", "failedWrites=+2") ==
                "ambiguous_outcome",
            "mon1307 intel: signed failedWrites ambiguous");
        check(Diagnose("success", "failedWrites=۲") ==
                "ambiguous_outcome",
            "mon1307 intel: fa-digit failedWrites ambiguous");
        check(Diagnose("success", "failedWrites=۰") ==
                "verified_success",
            "mon1307 intel: fa-digit zero clean");
        check(Diagnose("success", "timeoutMs: 30000; verified") ==
                "verified_success",
            "mon1307 intel: colon budget not timeout");
        check(Diagnose(" success ", "verified") ==
                "verified_success",
            "mon1307 intel: padded status success");
    }

    private static void IntelligenceTraps(
        Action<bool, string> check)
    {
        // Substring traps + composition priority.
        check(Diagnose("success",
                "impartial review verified") ==
                "verified_success",
            "mon1307 intel: impartial not partial");
        check(MonitorIntelligence.Diagnose("ui", "render",
                "failed", "Japanese text").RootCause !=
                "office_pane_chrome",
            "mon1307 intel: Japanese not pane");
        check(MonitorIntelligence.Diagnose("ui", "render",
                "failed", "stylesheet failed").RootCause !=
                "office_target_missing",
            "mon1307 intel: stylesheet not sheet");
        check(MonitorIntelligence.Diagnose("ui", "render",
                "failed", "entitled user").RootCause !=
                "office_pane_chrome",
            "mon1307 intel: entitled not title");
        check(MonitorIntelligence.Diagnose("ui", "render",
                "failed", "whiteboard failed").RootCause !=
                "ui_contrast_or_bidi",
            "mon1307 intel: whiteboard not white");
        check(MonitorIntelligence.Diagnose("capability",
                "composition_compile", "spec_error",
                "incomplete formula sheet spec").RootCause ==
                "composition_spec",
            "mon1307 intel: composition spec priority");
    }

    private static void DiagnosticCanon(
        Action<bool, string> check)
    {
        // Padded trace/session/outcome/provider dropped the
        // event or its failure; bare <redacted> particle
        // vanished on Collect double-clean.
        var report = DiagnosticReport.Analyze(new[]
        {
            new JObject
            {
                ["event"] = "request_complete",
                ["traceId"] = " 0123456789abcdef ",
                ["sessionId"] = " abcdef0123456789 ",
                ["status"] = "success",
                ["outcome"] = " failure ",
                ["provider"] = " groq ",
                ["target"] = "https:<redacted>",
                ["elapsedMs"] = "20000",
                ["tsUtc"] = "2026-12-24T00:00:00.000Z"
            }
        });
        string text = report.ToString(
            Newtonsoft.Json.Formatting.None);
        check(text.Contains("0123456789abcdef"),
            "mon1307 report: padded trace kept");
        check(text.Contains("abcdef0123456789"),
            "mon1307 report: padded session kept");
        check(text.Contains("\"outcome\":\"failure\""),
            "mon1307 report: padded outcome kept");
        check(text.Contains("groq"),
            "mon1307 report: padded provider kept");
        check(text.Contains("https:<redacted>"),
            "mon1307 report: bare redacted particle kept");
        check(text.Contains("20000"),
            "mon1307 report: string elapsedMs kept");
    }

    private static void DualDateLikeField(
        Action<bool, string> check)
    {
        // Date-like operation hashed raw at record time but
        // Date-token-normalized at verify: permanent
        // hashChainBreaks false disagreement.
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1307-dual-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            DualMonitor.Reset();
            var ev = new JObject
            {
                ["id"] = "d1",
                ["sessionId"] = "0123456789abcdef",
                ["seq"] = 1,
                ["tsUtc"] = "2026-12-24T08:00:00.000Z",
                ["severity"] = "error",
                ["category"] = "test",
                ["operation"] = "2026-12-24T10:00:00+04:30",
                ["status"] = "failed",
                ["outcome"] = "failure",
                ["fingerprint"] = "fp-d1",
                ["host"] = "Excel",
                ["traceId"] = "no-trace"
            };
            DualMonitor.Record(ev);
            System.Collections.Generic.List<JObject> ignored;
            var cmp = DualMonitor.CompareAndExport(
                new JArray { ev },
                new DualMonitor.EvictionAllowance(),
                out ignored);
            check((long)cmp["comparison"]["hashChainBreaks"]
                    == 0,
                "mon1307 dual: date-like operation hash verifies");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            DualMonitor.Reset();
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
