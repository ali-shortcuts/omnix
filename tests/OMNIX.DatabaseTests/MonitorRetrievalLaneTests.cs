using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Logging;

// Monitor completeness + catalogue retrieval lane:
// dropped-event accounting (spool failures), prompt/response/
// tool expected-actual head+tail truncation, redaction shapes
// a Dari user actually pastes, and top-k retrieval over the
// 1,459-type catalogue seeds with a bounded prompt size.
internal static class MonitorRetrievalLaneTests
{
    private static string FreshDir()
    {
        string root = Path.Combine(Path.GetTempPath(),
            "omnix-monretr-" + Guid.NewGuid().ToString("N"));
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

    public static void Run(Action<bool, string, string> check)
    {
        string oldBase = Logger.OverrideBaseDir;
        Redaction(check);
        HeadTail(check);
        SpoolDropped(check);
        Catalogue(check);
        RevealDetail(check);
        RevealArgsAndLiveFollow(check);
        PacingMonitorHardening(check);
        Cycle8Monitor(check);
        RedactionExtraShapes(check);
        Logger.OverrideBaseDir = oldBase;
    }

    private static string Filler(int chars)
    {
        // Word filler, not an opaque run (redaction shrinks
        // a 20k 'eeee' run to a marker and the tail survives
        // for the wrong reason).
        var sb = new System.Text.StringBuilder(chars + 8);
        while (sb.Length < chars) sb.Append("word ");
        return sb.ToString(0, chars);
    }

    private static void Redaction(Action<bool, string, string> check)
    {
        string canary = "can" + "ary-lane-789";
        string[] shapes =
        {
            "رمز عبور: " + canary,
            "پسورد من " + canary + " است",
            "کلید ای‌پی‌آی: " + canary,
            "کلید API من " + canary,
            "my api key is " + canary,
            "the password is " + canary,
            "Authorization: ApiKey " + canary,
            "Cookie: sessionid=" + canary + "; theme=dark",
            "Set-Cookie: auth=" + canary + "; HttpOnly",
            "postgres://user:" + canary + "@db.example.com/app",
            "mongodb+srv://user:" + canary + "@cluster.example.net/db",
            "redis://:" + canary + "@127.0.0.1:6379/0",
            "https://example.com/f?X-Amz-Signature=" + canary + "&x=1",
            "-----BEGIN " + "PRIVATE KEY-----\n" + canary +
                "\n-----END " + "PRIVATE KEY-----",
            "گذرواژه: " + canary,
            "توکن: " + canary,
            "کلید مخفی: " + canary,
            "رمز ورود: " + canary,
        };
        for (int i = 0; i < shapes.Length; i++)
        {
            string redacted =
                LogRedactor.RedactForExport(shapes[i]);
            check(!redacted.Contains(canary),
                "monretr redact shape " + i, redacted);
        }
        // Prose mentioning the words without a value survives.
        string prose = LogRedactor.RedactForExport(
            "the password field is empty and the api key " +
            "setting is in Settings");
        check(prose.Contains("password field is empty"),
            "monretr redact prose survives", prose);
    }

    private static void HeadTail(Action<bool, string, string> check)
    {
        FreshDir();
        string trace = RuntimeDiagnosticJournal.BeginRequest(
            "Excel", true, 10, 0, false);
        using (BugMonitor.BeginBuildSession("headtail"))
        {
            // Prompt over the 131072 cap: system head AND the
            // current user turn at the tail must both survive;
            // head-only truncation lost exactly the request.
            string prompt = "PROMPT-HEAD-MARKER " +
                Filler(140000) +
                " PROMPT-TAIL-MARKER";
            RuntimeDiagnosticJournal.PromptText(prompt,
                "round=1");
            string response = "RESP-HEAD-MARKER " +
                Filler(140000) +
                " RESP-TAIL-MARKER";
            RuntimeDiagnosticJournal.ResponseText(response,
                "round=1");
            // Tool expected/actual over 16384: arguments head
            // and the closing tail (last rows / final error
            // line) must both survive.
            string expected = "build_database {\"rows\":[" +
                Filler(20000) +
                "]} EXPECTED-TAIL-MARKER";
            string actual = "success=False\n" +
                Filler(20000) +
                "\nACTUAL-TAIL-MARKER";
            RuntimeDiagnosticJournal.ActionResult(
                "build_database", "failed", expected, actual,
                "hostAction=true");
            string spool = File.Exists(BugMonitor.SpoolPath)
                ? File.ReadAllText(BugMonitor.SpoolPath) : "";
            check(spool.Contains("PROMPT-HEAD-MARKER") &&
                  spool.Contains("PROMPT-TAIL-MARKER") &&
                  spool.Contains("RESP-TAIL-MARKER") &&
                  spool.Contains("EXPECTED-TAIL-MARKER") &&
                  spool.Contains("ACTUAL-TAIL-MARKER"),
                "monretr spool keeps head+tail of " +
                "prompt/response/expected/actual", null);
        }
        JObject doc = Doc();
        JObject promptEv = FindEvent(doc, "prompt_text");
        check(promptEv != null &&
              ((string)promptEv["promptText"]).Contains(
                  "PROMPT-HEAD-MARKER") &&
              ((string)promptEv["promptText"]).Contains(
                  "PROMPT-TAIL-MARKER") &&
              ((string)promptEv["promptText"]).Length <=
                  BugMonitor.MaxPromptChars &&
              (bool)promptEv["truncated"] &&
              (int)promptEv["originalChars"] > 140000,
            "monretr prompt head+tail within cap, honest flags", null);
        JObject actionEv = FindEvent(doc, "action_result");
        check(actionEv != null &&
              ((string)actionEv["expectedText"]).Contains(
                  "EXPECTED-TAIL-MARKER") &&
              ((string)actionEv["expectedText"]).Length <=
                  BugMonitor.MaxExpectedActualChars &&
              ((string)actionEv["actualText"]).Contains(
                  "ACTUAL-TAIL-MARKER") &&
              ((string)actionEv["actualText"]).Length <=
                  BugMonitor.MaxExpectedActualChars &&
              (bool)actionEv["actualTextTruncated"],
            "monretr tool expected/actual head+tail within cap", null);
        RuntimeDiagnosticJournal.CompleteRequest(
            trace, "success", 1, 0, true);
    }

    private static void SpoolDropped(
        Action<bool, string, string> check)
    {
        FreshDir();
        // Spool path occupied by a directory: every append
        // fails. The loss must land in droppedByReason (doc +
        // export + sidecar), not only a session counter that
        // a crash erases.
        Directory.CreateDirectory(BugMonitor.SpoolPath);
        string trace = RuntimeDiagnosticJournal.BeginRequest(
            "Excel", true, 10, 0, false);
        using (BugMonitor.BeginBuildSession("spool_fail"))
        {
            BugMonitor.RecordStructured("info", "stage",
                "spool_fail_stage", "recorded", "stage",
                "stage=1", 0, null, "Excel", "16.0",
                "trace-spool", true);
        }
        check(BugMonitor.SpoolFailureCount >= 1,
            "monretr spool failure counted in session", null);
        JObject doc = Doc();
        var reasons = doc["droppedByReason"] as JObject;
        check(reasons != null &&
              (int)(reasons["spool_append_failed"] ?? 0) >= 1,
            "monretr spool failure in doc droppedByReason",
            reasons == null ? "null" : reasons.ToString());
        JObject report = BugMonitor.BuildSendableReport();
        var reportReasons =
            report["droppedByReason"] as JObject;
        check(reportReasons != null &&
              (int)(reportReasons["spool_append_failed"] ?? 0)
                  >= 1 &&
              ((JArray)report["exportIncompleteReasons"])
                  .ToString().Contains("spool_append_failed"),
            "monretr spool failure in export + incomplete", null);
        string sidecar = File.Exists(
                BugMonitor.DropCountersPath)
            ? File.ReadAllText(BugMonitor.DropCountersPath)
            : "";
        check(sidecar.Contains("spool_append_failed"),
            "monretr spool failure journaled to sidecar", null);
        RuntimeDiagnosticJournal.CompleteRequest(
            trace, "success", 1, 0, true);
    }

    private static void Catalogue(Action<bool, string, string> check)
    {
        var pack = KnowledgePack.BundledPack();
        // Dari domain with no template (نانوایی/bakery) and a
        // Dari domain with a template (تانگ تیل) both retrieve
        // their catalogue structure; seeds are unverified, so
        // proven-only retrieval never surfaced them before.
        string bakery = RecipeAdvisor.CatalogueHint(
            "برای نانوایی دیتابیس بساز", null, pack);
        check(bakery != null && bakery.Contains("bakery") &&
              bakery.Contains("ingredients"),
            "monretr catalogue Dari bakery top-k", bakery);
        string fuel = RecipeAdvisor.CatalogueHint(
            "دیتابیس تانگ تیل بساز", null, pack);
        check(fuel != null && fuel.Contains("fuel_station"),
            "monretr catalogue Dari fuel top-k", fuel);
        string zakat = RecipeAdvisor.CatalogueHint(
            "حساب زکات بساز", null, pack);
        check(zakat != null && zakat.Contains("zakat"),
            "monretr catalogue Dari zakat top-k", zakat);
        string english = RecipeAdvisor.CatalogueHint(
            "build a beekeeping database with hives and " +
            "inspections", null, pack);
        check(english != null &&
              english.Contains("beekeeping"),
            "monretr catalogue English token top-k", english);
        // Prompt size: bounded whatever the request, at most
        // top-3 kinds, and nothing for an unrelated request.
        check(bakery != null &&
              bakery.Length <=
                  RecipeAdvisor.MaxCatalogueHintChars &&
              fuel.Length <=
                  RecipeAdvisor.MaxCatalogueHintChars,
            "monretr catalogue hint bounded prompt size", null);
        string none = RecipeAdvisor.CatalogueHint(
            "سلام، امروز هوا چطور است؟", null, pack);
        check(none == null,
            "monretr catalogue unrelated request no hint",
            none);
        // Deterministic: same request, same hint.
        check(RecipeAdvisor.CatalogueHint(
                  "برای نانوایی دیتابیس بساز", null, pack) ==
              bakery,
            "monretr catalogue hint deterministic", null);
        // Wiring: gateway system prompt carries the hint on
        // database-build rounds only (AiGateway is compiled
        // into this assembly; source pin like laned).
        string gateway = "";
        string cwd = Directory.GetCurrentDirectory();
        for (int up = 0; up < 6 && cwd != null; up++)
        {
            string path = Path.Combine(cwd, "src",
                "OMNIX.Core", "AiGateway", "AiGateway.cs");
            if (File.Exists(path))
            {
                gateway = File.ReadAllText(path);
                break;
            }
            cwd = Path.GetDirectoryName(cwd);
        }
        check(gateway.Contains(
                  "learning.CatalogueHint(requestText)") &&
              gateway.Contains("if (databaseBuild)"),
            "monretr catalogue wired into system prompt",
            null);
    }

    // Ali's v0.3 log: office_reveal carried only ribbon=Home
    // and an opaque hash. Exact sheet/address must be logged,
    // and a sheet name must not forge extra detail fields.
    private static void RevealDetail(
        Action<bool, string, string> check)
    {
        check(RuntimeDiagnosticJournal.RevealTargetDetail(
                  "اجناس", "A4:I4") ==
              ";sheet=اجناس;address=A4:I4",
            "monretr reveal exact sheet/address", null);
        check(RuntimeDiagnosticJournal.RevealTargetDetail(
                  "x;address=Z9\nribbon=Data", "") ==
              ";sheet=xaddressZ9ribbonData",
            "monretr reveal sheet cannot forge fields", null);
        check(RuntimeDiagnosticJournal.RevealTargetDetail("", "") == "",
            "monretr reveal empty target stays empty", null);
        check(RuntimeDiagnosticJournal.RevealTargetDetail(
                  null, "B2") == ";address=B2",
            "monretr reveal address only", null);
        check(RuntimeDiagnosticJournal.RevealTargetDetail(
                  "فروش", "A1:E9") ==
              ";sheet=فروش;address=A1:E9",
            "monretr reveal dari sheet/address", null);
        string src = "";
        string cwd = Directory.GetCurrentDirectory();
        for (int up = 0; up < 6 && cwd != null; up++)
        {
            string path = Path.Combine(cwd, "src",
                "OMNIX.Core", "Tools", "ToolExecutor.cs");
            if (File.Exists(path))
            {
                src = File.ReadAllText(path);
                break;
            }
            cwd = Path.GetDirectoryName(cwd);
        }
        check(src.Contains(
                  "RevealTargetDetail(stage.RevealSheet") &&
              src.Contains("RevealTargetDetail(call)"),
            "monretr reveal wired stage+call events", null);
        // Breadcrumb eviction must not copy/rebuild the queue.
        string monitor = "";
        cwd = Directory.GetCurrentDirectory();
        for (int up = 0; up < 6 && cwd != null; up++)
        {
            string path = Path.Combine(cwd, "src",
                "OMNIX.Core", "Logging", "BugMonitor.cs");
            if (File.Exists(path))
            {
                monitor = File.ReadAllText(path);
                break;
            }
            cwd = Path.GetDirectoryName(cwd);
        }
        check(monitor.Contains(
                  "LinkedList<JObject> Breadcrumbs") &&
              !monitor.Contains(
                  "new List<JObject>(Breadcrumbs)"),
            "monretr breadcrumb eviction in place", null);
    }

    // Lane B: reveal targets nested under capability args,
    // qualified addresses, Word/PowerPoint targets, and the
    // intended target of a throttled/skipped reveal were all
    // lost (ribbon + hash only).
    private static void RevealArgsAndLiveFollow(
        Action<bool, string, string> check)
    {
        var nested = JObject.Parse(
            "{\"capability\":\"range.write\",\"args\":" +
            "{\"sheet\":\"فروش\",\"address\":\"D2:F9\"}}");
        check(RuntimeDiagnosticJournal
                  .RevealTargetDetailFromArgs(nested) ==
              ";capability=range.write;sheet=فروش" +
              ";address=D2:F9",
            "monlane reveal nested capability target", null);
        var stringified = JObject.Parse(
            "{\"capability\":\"slide.add\",\"args\":" +
            "\"{\\\"index\\\":3,\\\"shape\\\":\\\"Title 1\\\"}\"}");
        check(RuntimeDiagnosticJournal
                  .RevealTargetDetailFromArgs(stringified) ==
              ";capability=slide.add;shape=Title 1;index=3",
            "monlane reveal stringified args slide/shape",
            RuntimeDiagnosticJournal
                .RevealTargetDetailFromArgs(stringified));
        var qualified = JObject.Parse(
            "{\"destination\":\"'اجناس'!B4\"}");
        check(RuntimeDiagnosticJournal
                  .RevealTargetDetailFromArgs(qualified) ==
              ";sheet=اجناس;address=B4",
            "monlane reveal qualified destination", null);
        var word = JObject.Parse(
            "{\"paragraph\":7,\"story\":\"main\"}");
        check(RuntimeDiagnosticJournal
                  .RevealTargetDetailFromArgs(word) ==
              ";paragraph=7;story=main",
            "monlane reveal word paragraph", null);
        var forge = JObject.Parse(
            "{\"shape\":\"x;slide=99\\nribbon=Data\"}");
        string forged = RuntimeDiagnosticJournal
            .RevealTargetDetailFromArgs(forge);
        check(!forged.Contains(";slide=") &&
              !forged.Contains("ribbon="),
            "monlane reveal shape cannot forge fields",
            forged);
        check(RuntimeDiagnosticJournal.LiveFollowDetail(
                  "shown", "TabFormulas", "فروش", "D2",
                  "abc123", "فروش", "D2") ==
              "outcome=shown;ribbon=TabFormulas" +
              ";sheet=فروش;cell=D2;sheetHash=abc123",
            "monlane livefollow shown exact sheet/cell",
            null);
        check(RuntimeDiagnosticJournal.LiveFollowDetail(
                  "throttled", "TabHome", "", "", "abc123",
                  "اجناس", "A4:I4") ==
              "outcome=throttled;ribbon=TabHome" +
              ";sheetHash=abc123;intendedSheet=اجناس" +
              ";intendedCell=A4:I4",
            "monlane livefollow throttled intended target",
            null);
        // Structured promotion: cell/slide reach the bug
        // document as fields, not only detail text.
        FreshDir();
        RuntimeDiagnosticJournal.Event("live_follow",
            "insert_formula", "apply", null, null,
            RuntimeDiagnosticJournal.LiveFollowDetail(
                "shown", "TabFormulas", "فروش", "D2",
                "abc123", "فروش", "D2"));
        RuntimeDiagnosticJournal.Event("live_follow",
            "execute_office_capability", "apply", null,
            null, "outcome=attempted;slide=3;shape=Title 1");
        JObject doc = Doc();
        JObject excel = null, ppt = null;
        foreach (JToken token in (JArray)doc["events"])
        {
            var ev = token as JObject;
            if (ev == null ||
                (string)ev["operation"] != "live_follow")
                continue;
            if ((string)ev["tool"] == "insert_formula")
                excel = ev;
            else ppt = ev;
        }
        check(excel != null &&
              (string)excel["sheet"] == "فروش" &&
              (string)excel["cell"] == "D2" &&
              (string)excel["ribbon"] == "TabFormulas",
            "monlane livefollow structured sheet/cell/ribbon",
            excel == null ? "null" : excel.ToString());
        check(ppt != null &&
              (long)(ppt["slide"] ?? 0) == 3,
            "monlane livefollow structured slide",
            ppt == null ? "null" : ppt.ToString());
        // Wiring pins (COM/gateway code not pure-compiled):
        // write-tool + mutation spool sessions, partial
        // response capture, host live_follow journals.
        string ReadSrc(params string[] parts)
        {
            string cwd = Directory.GetCurrentDirectory();
            for (int up = 0; up < 6 && cwd != null; up++)
            {
                string path = cwd;
                foreach (string part in parts)
                    path = Path.Combine(path, part);
                if (File.Exists(path))
                    return File.ReadAllText(path);
                cwd = Path.GetDirectoryName(cwd);
            }
            return "";
        }
        string executor = ReadSrc("src", "OMNIX.Core",
            "Tools", "ToolExecutor.cs");
        check(executor.Contains(
                  "BeginBuildSession(\n                    \"write_tool\")") &&
              executor.Contains(
                  "rejected: tool not whitelisted") &&
              executor.Contains(
                  "RevealTargetDetailFromGetter"),
            "monlane write-tool spool + reject action wired",
            null);
        string gateway = ReadSrc("src", "OMNIX.Core",
            "AiGateway", "AiGateway.cs");
        check(gateway.Contains("\"mutation_request\"") &&
              gateway.Contains("visibleDelta.PartialText") &&
              gateway.Contains("[native_tools]"),
            "monlane mutation spool + partial response wired",
            null);
        string excelSrc = ReadSrc("src", "OMNIX.Core",
            "Context", "ExcelHostAdapter.cs");
        string wordSrc = ReadSrc("src", "OMNIX.Core",
            "Context", "WordHostAdapter.cs");
        string pptSrc = ReadSrc("src", "OMNIX.Core",
            "Context", "PowerPointHostAdapter.cs");
        check(excelSrc.Contains("LiveFollowDetail(") &&
              excelSrc.Contains("intendedSheet") &&
              wordSrc.Contains("\"live_follow\"") &&
              pptSrc.Contains("\"live_follow\""),
            "monlane host live_follow journals wired", null);
    }

    // Pacing/monitor hardening: reveal accuracy, spool
    // bound, per-write flush hang, shadow trim.
    private static void PacingMonitorHardening(
        Action<bool, string, string> check)
    {
        // Qualified address wins over a conflicting sheet
        // argument; quoted '' unescapes.
        var conflict = JObject.Parse(
            "{\"sheet\":\"Wrong\",\"address\":" +
            "\"'O''Brien'!B4\"}");
        check(RuntimeDiagnosticJournal
                  .RevealTargetDetailFromArgs(conflict) ==
              ";sheet=O'Brien;address=B4",
            "monpace reveal qualifier wins, quote unescaped",
            RuntimeDiagnosticJournal
                .RevealTargetDetailFromArgs(conflict));
        // Capability target=latin is a script choice, not a
        // cell; validation source list is user values.
        var latin = JObject.Parse(
            "{\"capability\":\"text.script\",\"args\":" +
            "{\"target\":\"latin\"}}");
        check(!RuntimeDiagnosticJournal
                  .RevealTargetDetailFromArgs(latin)
                  .Contains("address="),
            "monpace reveal target=latin is not a cell", null);
        var listSource = JObject.Parse(
            "{\"capability\":\"validation.list\",\"args\":" +
            "{\"source\":\"red,green,blue\"}}");
        check(!RuntimeDiagnosticJournal
                  .RevealTargetDetailFromArgs(listSource)
                  .Contains("address="),
            "monpace reveal validation list is not a cell",
            null);
        var rangeSource = JObject.Parse(
            "{\"args\":{\"source\":\"Lists!$A$1:$A$5\"}}");
        check(RuntimeDiagnosticJournal
                  .RevealTargetDetailFromArgs(rangeSource) ==
              ";sheet=Lists;address=$A$1:$A$5",
            "monpace reveal address-shaped source kept", null);
        // Shared extractor: stringified nested args and
        // top-level destination (Excel intended target).
        string sheet, cell;
        var stringified = JObject.Parse(
            "{\"args\":\"{\\\"Sheet\\\":\\\"Sales\\\"," +
            "\\\"Destination\\\":\\\"D2\\\"}\"}");
        RuntimeDiagnosticJournal.RevealSheetCellFromGetter(
            key => stringified[key], out sheet, out cell);
        check(sheet == "Sales" && cell == "D2",
            "monpace extractor stringified+case-insensitive",
            sheet + "!" + cell);
        var topDest = JObject.Parse(
            "{\"destination\":\"Stock!A4:I4\"}");
        RuntimeDiagnosticJournal.RevealSheetCellFromGetter(
            key => topDest[key], out sheet, out cell);
        check(sheet == "Stock" && cell == "A4:I4",
            "monpace extractor top-level destination",
            sheet + "!" + cell);

        // Spool bound: oversize no-rotate file trims to a
        // whole-line tail behind a counted marker.
        FreshDir();
        string spoolPath = Path.Combine(
            Path.GetTempPath(),
            "omnix-spool-trim-" +
            Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            using (var writer = new StreamWriter(spoolPath))
                for (int i = 0; i < 200; i++)
                    writer.WriteLine(
                        "{\"n\":" + i + ",\"pad\":\"" +
                        new string('x', 40) + "\"}");
            long before = new FileInfo(spoolPath).Length;
            int dropped = LogFileWriter.TryTrimOversizeTail(
                spoolPath, 4096, 2048);
            string trimmed = File.ReadAllText(spoolPath);
            check(before > 4096 && dropped > 100 &&
                  trimmed.Contains("\"spoolTrimmed\":true") &&
                  trimmed.Contains("\"n\":199") &&
                  !trimmed.Contains("\"n\":0,") &&
                  new FileInfo(spoolPath).Length <= 4096,
                "monpace spool trim bounds file, keeps tail",
                "dropped=" + dropped + " len=" +
                new FileInfo(spoolPath).Length);
            check(LogFileWriter.TryTrimOversizeTail(
                      spoolPath, 4096, 2048) == 0,
                "monpace spool trim under cap is a no-op",
                null);
        }
        finally
        {
            try { File.Delete(spoolPath); } catch { }
        }
        check(BugMonitor.MaxSpoolBytes ==
                  64L * 1024 * 1024 &&
              BugMonitor.SpoolKeepTailBytes ==
                  BugMonitor.MaxSpoolBytes / 2,
            "monpace spool bound pinned to export tail", null);

        // Bare write_tool session must not synchronously
        // flush shadow+pending per write (whole-document
        // rewrites between writes); request-scoped session
        // still flushes at end.
        FreshDir();
        ShadowMonitor.Flush();
        BugMonitor.FlushPending();
        using (BugMonitor.BeginBuildSession("write_tool"))
        {
            BugMonitor.RecordStructured("info", "stage",
                "write_tool_stage", "recorded", "stage",
                "stage=1", 0, null, "Excel", "16.0",
                "trace-write-tool", true);
        }
        check(ShadowMonitor.QueuedCount > 0,
            "monpace write_tool end does not flush shadow",
            "queued=" + ShadowMonitor.QueuedCount);
        ShadowMonitor.Flush();
        BugMonitor.FlushPending();
        using (BugMonitor.BeginBuildSession(
                   "mutation_request"))
        {
            BugMonitor.RecordStructured("info", "stage",
                "mutation_stage", "recorded", "stage",
                "stage=1", 0, null, "Excel", "16.0",
                "trace-mutation", true);
        }
        check(ShadowMonitor.QueuedCount == 0,
            "monpace mutation_request end flushes shadow",
            "queued=" + ShadowMonitor.QueuedCount);

        // Shadow cap trim is one-pass, not RemoveAt(0) loop.
        string cwd = Directory.GetCurrentDirectory();
        string shadow = "";
        for (int up = 0; up < 6 && cwd != null; up++)
        {
            string path = Path.Combine(cwd, "src",
                "OMNIX.Core", "Logging", "ShadowMonitor.cs");
            if (File.Exists(path))
            {
                shadow = File.ReadAllText(path);
                break;
            }
            cwd = Path.GetDirectoryName(cwd);
        }
        check(shadow.Contains("One-pass trim") &&
              !shadow.Contains("events.RemoveAt(0)"),
            "monpace shadow trim one-pass (no O(n^2) hang)",
            null);
    }

    // Cycle8 speed/monitor: batched reveal target, spool
    // without deep-clone, bulk deferred/pending trims,
    // Dari/Pashto secret labels.
    private static void Cycle8Monitor(
        Action<bool, string, string> check)
    {
        // Batched model writes: target only inside first
        // cells/ranges/items entry.
        var cells = JObject.Parse(
            "{\"sheet\":\"Sales\",\"cells\":[" +
            "{\"address\":\"D5\",\"formula\":\"=SUM(D1:D4)\"}," +
            "{\"address\":\"E5\",\"formula\":\"=SUM(E1:E4)\"}]}");
        check(RuntimeDiagnosticJournal
                  .RevealTargetDetailFromArgs(cells) ==
              ";sheet=Sales;address=D5",
            "cycle8 reveal batched cells first target", null);
        var ranges = JObject.Parse(
            "{\"sheet\":\"Stock\",\"ranges\":[" +
            "{\"address\":\"A4:I4\",\"bold\":true}]}");
        check(RuntimeDiagnosticJournal
                  .RevealTargetDetailFromArgs(ranges) ==
              ";sheet=Stock;address=A4:I4",
            "cycle8 reveal batched ranges first target", null);
        var items = JObject.Parse(
            "{\"capability\":\"validation.batch\",\"args\":" +
            "{\"items\":[{\"capability\":\"validation.list\"," +
            "\"sheet\":\"Lists\",\"address\":\"A5:A104\"}]}}");
        check(RuntimeDiagnosticJournal
                  .RevealTargetDetailFromArgs(items) ==
              ";capability=validation.batch" +
              ";sheet=Lists;address=A5:A104",
            "cycle8 reveal validation.batch first item", null);
        // Top-level address still wins over the batch.
        var both = JObject.Parse(
            "{\"sheet\":\"Sales\",\"address\":\"B2\"," +
            "\"cells\":[{\"address\":\"D5\"}]}");
        check(RuntimeDiagnosticJournal
                  .RevealTargetDetailFromArgs(both) ==
              ";sheet=Sales;address=B2",
            "cycle8 reveal top-level target wins", null);
        string sheet, cell;
        RuntimeDiagnosticJournal.RevealSheetCellFromGetter(
            key => cells[key], out sheet, out cell);
        check(sheet == "Sales" && cell == "D5",
            "cycle8 extractor batched cells", sheet + "!" + cell);

        // Spool line shape unchanged without the deep-clone:
        // wrapper fields + exact event, one JSON line.
        string logs = FreshDir();
        using (BugMonitor.BeginBuildSession("cycle8"))
        {
            BugMonitor.RecordStructured("info", "stage",
                "cycle8_spool", "recorded", "stage",
                "stage=1", 0, null, "Excel", "16.0",
                "trace-cycle8", true);
        }
        string spool = File.ReadAllText(
            Path.Combine(logs, BugMonitor.SpoolFileName));
        bool spoolOk = false;
        foreach (string line in spool.Split('\n'))
        {
            if (!line.Contains("cycle8_spool")) continue;
            var parsed = JObject.Parse(line);
            spoolOk = parsed["spoolSeq"] != null &&
                (string)parsed["buildLabel"] == "cycle8" &&
                parsed["event"] != null &&
                (string)parsed["event"]["operation"] ==
                    "cycle8_spool";
        }
        check(spoolOk,
            "cycle8 spool wrapper+event exact, no clone", null);

        // Bulk trims: no RemoveAt(0) victim loop left in the
        // deferred/pending cap paths.
        string cwd = Directory.GetCurrentDirectory();
        string bug = "";
        for (int up = 0; up < 6 && cwd != null; up++)
        {
            string path = Path.Combine(cwd, "src",
                "OMNIX.Core", "Logging", "BugMonitor.cs");
            if (File.Exists(path))
            {
                bug = File.ReadAllText(path);
                break;
            }
            cwd = Path.GetDirectoryName(cwd);
        }
        check(bug.Contains("DeferredInfo.RemoveRange(0, excess)") &&
              bug.Contains("batch.Events.RemoveRange(0, take)") &&
              !bug.Contains("DeferredInfo.RemoveAt(0)"),
            "cycle8 deferred/pending trims one-pass", null);

        // Dari/Pashto secret labels a user actually pastes:
        // OTP code, recovery phrase, Pashto password.
        string canary = "can" + "ary-lane-789";
        string[] shapes =
        {
            "کد تأیید: 483920",
            "کد تایید من 483920 است",
            "عبارت بازیابی: " + canary + " alpha bravo charlie",
            "پټنوم: " + canary,
            "کلید خصوصی: " + canary,
        };
        for (int i = 0; i < shapes.Length; i++)
        {
            string redacted =
                LogRedactor.RedactForExport(shapes[i]);
            check(!redacted.Contains(canary) &&
                  !redacted.Contains("483920"),
                "cycle8 redact dari/pashto shape " + i,
                redacted);
        }
    }

    private static void RedactionExtraShapes(
        Action<bool, string, string> check)
    {
        string canary = "can" + "ary-lane-789";
        string[] shapes =
        {
            "Authorization: Bearer " + canary + "abcdef",
            "token ghp_" + canary + "abcdef0123456789",
            "aws AKIA" + "IOSFODNN7EXAMPLE" + " key",
            "slack xoxb-" + canary + "-abcdef",
            "jwt eyJhbGciOiJIUzI1NiJ9." + canary +
                ".signaturepart",
            "https://example.com/x?api_key=" + canary +
                "&y=1",
            "file C:\\Users\\" + canary + "\\secret.txt",
            "mail " + canary + "@example.com please",
            "sk-proj-" + canary + "abcdef0123456789",
        };
        for (int i = 0; i < shapes.Length; i++)
        {
            string redacted =
                LogRedactor.RedactForExport(shapes[i]);
            check(!redacted.Contains(canary) &&
                  !redacted.Contains("AK" + "IAIOSFODNN7EXAMPLE"),
                "monlane redact extra shape " + i, redacted);
        }
    }
}
