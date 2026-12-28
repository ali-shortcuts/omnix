using System;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Logging;

// Monitor-lane bug hunt 2026-12-24 12:37 Kabul.
internal static class BughuntMon1237Tests
{
    public static void Run(Action<bool, string> check)
    {
        NegatedStatuses(check);
        FatalFreeForms(check);
        InferCategoryGaps(check);
        OutcomeSuccessUnverified(check);
        TabTokenBoundary(check);
        HostCanonicalForms(check);
        RedactorAlignment(check);
        RedactorStructuredLeaks(check);
        RedactorPersianAndNames(check);
        JsonSensitiveKeys(check);
    }

    private static void RedactorAlignment(Action<bool, string> check)
    {
        // Patterns/Replacements were misaligned for indices
        // 12,14-24,26-28,31,35,42,44: placeholders/labels wrong,
        // literal $n leaked, cascades ate whole URLs/paths.
        check(LogRedactor.Redact("mail ali@example.com end") ==
                "mail <redacted-email> end",
            "mon1237 redact: email placeholder");
        check(LogRedactor.Redact(
                "https://user:" + "pass123@host.example/path") ==
                "https://<redacted>@host.example/path",
            "mon1237 redact: userinfo keeps scheme and @");
        check(LogRedactor.Redact("key=AbCd1234EfGh") ==
                "key=<redacted>",
            "mon1237 redact: bare key keeps label");
        check(LogRedactor.Redact("api_key=AbCd1234EfGh") ==
                "api_key=<redacted>",
            "mon1237 redact: generic assignment keeps separator");
        check(LogRedactor.Redact("cookie: session=AbCd1234") ==
                "cookie: <redacted>",
            "mon1237 redact: cookie keeps label");
        check(LogRedactor.Redact("clientSecret=AbCd1234EfGh") ==
                "clientSecret=<redacted>",
            "mon1237 redact: clientSecret keeps label");
        check(LogRedactor.Redact(
                "-----BEGIN " + "PRIVATE KEY-----\nAbCd1234\n" +
                "-----END PRIVATE KEY-----") ==
                "<redacted-private-key>",
            "mon1237 redact: PEM placeholder");
        check(LogRedactor.Redact(
                "GET https://api.example.com/v1?k=v HTTP/1.1") ==
                "GET https://api.example.com/v1?<redacted> HTTP/1.1",
            "mon1237 redact: query keeps host and path");
        check(LogRedactor.Redact(
                @"C:\Users\AliSmith\Documents\book.xlsx") ==
                @"C:\Users\<user>\Documents\book.xlsx",
            "mon1237 redact: user path keeps folders");
        check(LogRedactor.Redact("rk" + "_live_AbCd1234EfGh5678") ==
                "<redacted-key>",
            "mon1237 redact: rk_live placeholder");
        check(LogRedactor.Redact("session=AbCd1234EfGh") ==
                "session=<redacted>",
            "mon1237 redact: session keeps label");
        check(LogRedactor.Redact("credentials=AbCd1234EfGh") ==
                "credentials=<redacted>",
            "mon1237 redact: credentials keeps separator");
        check(LogRedactor.Redact(
                "api_key%3DAbCd1234EfGh") ==
                "api_key%3D<redacted>",
            "mon1237 redact: encoded assignment keeps separator");
    }

    private static void RedactorStructuredLeaks(
        Action<bool, string> check)
    {
        // Brace-quoted connection-string password with ';' inside
        // leaked its tail; YAML block scalar second line and XML
        // CDATA/attribute/namespace values leaked whole.
        string conn = LogRedactor.Redact(
            "Server=db;User Id=sa;PWD=" + "{correct;horse battery};");
        check(!conn.Contains("horse") && !conn.Contains("battery"),
            "mon1237 redact: brace-quoted PWD whole");
        string yaml = LogRedactor.Redact(
            "api_key: >\n  AbCd1234EfGh\n  IjKl5678MnOp\nnext: 1");
        check(!yaml.Contains("AbCd1234") &&
              !yaml.Contains("IjKl5678"),
            "mon1237 redact: YAML block scalar all lines");
        string yamlPw = LogRedactor.Redact(
            "password: |\n  correct horse\n  battery staple\nx: 1");
        check(!yamlPw.Contains("correct") &&
              !yamlPw.Contains("battery"),
            "mon1237 redact: YAML literal password lines");
        check(!LogRedactor.Redact(
                "<api_key><![CDATA[AbCd1234EfGh]]></api_key>")
                .Contains("AbCd1234"),
            "mon1237 redact: XML CDATA value");
        check(!LogRedactor.Redact(
                "<api_key type=\"prod\">AbCd1234EfGh</api_key>")
                .Contains("AbCd1234"),
            "mon1237 redact: XML attribute element value");
        check(!LogRedactor.Redact(
                "<ns:api_key>AbCd1234EfGh</ns:api_key>")
                .Contains("AbCd1234"),
            "mon1237 redact: XML namespaced element value");
    }

    private static void RedactorPersianAndNames(
        Action<bool, string> check)
    {
        // Persian labels: no space after colon, formal گذرواژه,
        // ZWNJ رمز‌عبور (zero-width strip joined it past the
        // pattern), Arabic labels. Plain-text signature/camel
        // *Key names leaked short values.
        check(!LogRedactor.Redact("کلید:AbCd1234EfGh5678")
                .Contains("AbCd1234"),
            "mon1237 redact: fa label no space");
        check(!LogRedactor.Redact("گذرواژه: AbCd1234EfGh5678")
                .Contains("AbCd1234"),
            "mon1237 redact: fa formal password label");
        check(!LogRedactor.Redact("رمز‌عبور: AbCd1234EfGh5678")
                .Contains("AbCd1234"),
            "mon1237 redact: fa ZWNJ password label");
        check(!LogRedactor.Redact("كلمة المرور: AbCd1234EfGh5678")
                .Contains("AbCd1234"),
            "mon1237 redact: arabic password label");
        check(!LogRedactor.Redact("signature=AbCd1234EfGh5678")
                .Contains("AbCd1234"),
            "mon1237 redact: signature assignment");
        check(!LogRedactor.Redact("AccountKey=AbCd1234EfGh5678==")
                .Contains("AbCd1234"),
            "mon1237 redact: AccountKey camel");
        check(!LogRedactor.Redact("myRefreshToken=AbCd1234EfGh5678")
                .Contains("AbCd1234"),
            "mon1237 redact: myRefreshToken camel compound");
        check(!LogRedactor.Redact(
                "myapp://callback?code=AbCd1234EfGh5678&state=xyz")
                .Contains("AbCd1234"),
            "mon1237 redact: non-http scheme query code");
    }

    private static void JsonSensitiveKeys(Action<bool, string> check)
    {
        // JSON key list missed passphrase/backupCode/pass/totp/
        // clientAssertion: structured values passed unchanged.
        long seqNum = 720000000L +
            (DateTime.UtcNow.Ticks % 90000000L);
        Logger.RuntimeEventJson(
            "{\"seq\":" + seqNum +
            ",\"passphrase\":\"correct horse battery\"," +
            "\"backupCode\":\"AbCd1234\",\"pass\":\"hunter2xyz\"," +
            "\"totp\":\"123456\"," +
            "\"clientAssertion\":\"AbCd1234EfGh\"}");
        string found = null;
        foreach (string line in File.ReadAllLines(Path.Combine(
            Logger.LogsDir, "runtime-events.jsonl")))
            if (line.Contains(seqNum.ToString())) found = line;
        check(found != null && !found.Contains("correct horse") &&
              !found.Contains("AbCd1234") &&
              !found.Contains("hunter2xyz") &&
              !found.Contains("123456"),
            "mon1237 json: passphrase/backup/pass/totp redacted");
    }

    private static void NegatedStatuses(Action<bool, string> check)
    {
        // Substring failure markers fired inside negated/clean
        // status names: nonempty contains "empty", errorless and
        // no_error contain "error", untruncated/not_truncated
        // contain "truncat", failover_completed contains "fail".
        // Clean outcomes recorded as failures poisoned counts.
        check(!RuntimeDiagnosticJournal.IsFailureStatus("nonempty"),
            "mon1237 status: nonempty is not failure");
        check(!RuntimeDiagnosticJournal.IsFailureStatus("non_empty"),
            "mon1237 status: non_empty is not failure");
        check(!RuntimeDiagnosticJournal.IsFailureStatus("errorless"),
            "mon1237 status: errorless is not failure");
        check(!RuntimeDiagnosticJournal.IsFailureStatus("no_error"),
            "mon1237 status: no_error is not failure");
        check(!RuntimeDiagnosticJournal.IsFailureStatus("untruncated"),
            "mon1237 status: untruncated is not failure");
        check(!RuntimeDiagnosticJournal.IsFailureStatus("not_truncated"),
            "mon1237 status: not_truncated is not failure");
        check(!RuntimeDiagnosticJournal.IsFailureStatus(
                "failover_completed"),
            "mon1237 status: failover_completed is not failure");
        check(RuntimeDiagnosticJournal.IsFailureStatus("empty_response") &&
              RuntimeDiagnosticJournal.IsFailureStatus("error") &&
              RuntimeDiagnosticJournal.IsFailureStatus("output_truncated") &&
              RuntimeDiagnosticJournal.IsFailureStatus("apply_failed"),
            "mon1237 status: real failures still failure");
        check(RuntimeDiagnosticJournal.OutcomeOf("nonempty", null) !=
                "failure",
            "mon1237 status: nonempty outcome not failure");
    }

    private static void FatalFreeForms(Action<bool, string> check)
    {
        // "fatal-free"/"fatal_free" reassurance matched \bfatal\b
        // and recorded fatal severity.
        check(!BugMonitor.HasFatalWord("fatal-free startup"),
            "mon1237 fatal: fatal-free is not fatal");
        check(!BugMonitor.HasFatalWord("fatal_free run"),
            "mon1237 fatal: fatal_free is not fatal");
        check(BugMonitor.HasFatalWord("fatal crash in pane"),
            "mon1237 fatal: real fatal still fatal");
    }

    private static void InferCategoryGaps(Action<bool, string> check)
    {
        // Canonical categories exist (journal CategoryOf:
        // uninstall/tool/chat) but InferCategory buried these
        // source families in "general"/vsto_load.
        check(BugMonitor.InferCategory("Uninstaller",
                "uninstall cleanup failed", null) == "uninstall",
            "mon1237 infer: uninstaller is uninstall");
        check(BugMonitor.InferCategory("DatabaseBuilder",
                "database build failed", null) == "tool",
            "mon1237 infer: database builder is tool");
        check(BugMonitor.InferCategory("ChatView",
                "chat render failed", null) == "chat",
            "mon1237 infer: chat view is chat");
        check(BugMonitor.InferCategory("UpdateChecker",
                "update check failed", null) == "update",
            "mon1237 infer: update checker is update");
    }

    private static void OutcomeSuccessUnverified(
        Action<bool, string> check)
    {
        // outcome=success short-circuited before the verified=false
        // / failedWrites checks, folding ambiguous into success.
        check(RuntimeDiagnosticJournal.OutcomeOf("success",
                "outcome=success; verified=false") == "ambiguous",
            "mon1237 outcome: success+unverified is ambiguous");
        check(RuntimeDiagnosticJournal.OutcomeOf("completed",
                "outcome=success; failedWrites=2") == "ambiguous",
            "mon1237 outcome: success+failedWrites is ambiguous");
        check(RuntimeDiagnosticJournal.OutcomeOf("success",
                "outcome=success; verified=true; failedWrites=0") ==
                "success",
            "mon1237 outcome: verified success stays success");
    }

    private static void TabTokenBoundary(Action<bool, string> check)
    {
        // A tab after ';' (log-flattened detail) broke the strict
        // token boundary, so outcome=ambiguous was missed and a
        // success status folded the ambiguous outcome away.
        check(RuntimeDiagnosticJournal.OutcomeOf("success",
                "tool=write;\toutcome=ambiguous") == "ambiguous",
            "mon1237 token: tab boundary outcome seen");
        var tokens = RuntimeDiagnosticJournal.ParseDetailTokens(
            "tool=write;\tverified=false");
        string verified;
        check(tokens.TryGetValue("verified", out verified) &&
              verified == "false",
            "mon1237 token: tab boundary detail token parsed");
    }

    private static void HostCanonicalForms(Action<bool, string> check)
    {
        // "MS Word"/"word.exe" hosts were not canonicalized, so
        // byHost split Word into MSWord/word.exe buckets.
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mon1237-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            BugMonitor.OverrideLogsDir = dir;
            Logger.HostName = "Excel";
            check(BugMonitor.RecordEvent("error", "tool",
                    "mon1237_host_probe", "host probe", null,
                    "MS Word", "16.0", "trace-mon1237", true),
                "mon1237 host: MS Word event recorded");
            check(BugMonitor.RecordEvent("error", "tool",
                    "mon1237_host_probe2", "host probe 2", null,
                    "word.exe", "16.0", "trace-mon1237", true),
                "mon1237 host: word.exe event recorded");
            JObject doc = JObject.Parse(
                File.ReadAllText(BugMonitor.BugFilePath));
            int wordHosts = 0;
            foreach (JToken token in (JArray)doc["events"])
            {
                var ev = token as JObject;
                if (ev == null) continue;
                string op = (string)ev["operation"] ?? "";
                if (op.StartsWith("mon1237_host_probe") &&
                    (string)ev["host"] == "Word")
                    wordHosts++;
            }
            check(wordHosts == 2,
                "mon1237 host: MS Word and word.exe canonical Word");
            var byHost = doc["summary"]?["byHost"] as JObject;
            check(byHost != null && byHost["Word"] != null &&
                  byHost["MSWord"] == null &&
                  byHost["word.exe"] == null,
                "mon1237 host: byHost single Word bucket");
        }
        finally
        {
            BugMonitor.OverrideLogsDir = null;
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
