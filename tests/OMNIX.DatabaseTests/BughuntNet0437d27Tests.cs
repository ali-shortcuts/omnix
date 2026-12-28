using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;

// Providers bug-hunt lane (2026-12-27 04:37): SSE fields inside a
// JSON-array stream, Retry-After max-of-hints, Ask scope, log
// redaction XML/escaped keys, insufficient_quota pretty/error_code.
public static class BughuntNet0437d27Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }

    private static List<string> Lines(string stream)
    {
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(stream)))
            return new List<string>(SseLineReader.ReadDataLines(
                ms, CancellationToken.None));
    }

    public static void Run(Action<bool, string> check)
    {
        // G1 SSE-in-array: comment/event/id/retry lines between
        // pretty-array elements were fed to the array scanner and
        // malformed the whole reply.
        var arr = Lines(
            "[\n{\"choices\":[{\"delta\":{\"content\":\"hi\"}}]},\n" +
            ": keepalive\n" +
            "event: message\n" +
            "id: 42\n" +
            "retry: 1000\n" +
            "{\"choices\":[{\"delta\":{\"content\":\"yo\"}}]}\n]\n");
        check(arr.Count == 2 && arr[0].Contains("hi") &&
              arr[1].Contains("yo") &&
              !string.Join("|", arr).Contains("keepalive"),
            "net0437d27 sse: comment/event/id/retry inside array skipped");
        var arrData = Lines(
            "data: [{\"a\":1},\n: ping\ndata: {\"a\":2}]\n");
        check(arrData.Count == 2 && arrData[1].Contains("\"a\":2"),
            "net0437d27 sse: comment between data array parts skipped");
        var arrBad = Lines("[{\"a\":1} {\"a\":2}]\n");
        check(string.Join("|", arrBad).Contains("malformed") ||
              arrBad.Count != 2,
            "net0437d27 sse guard: missing comma still malformed");

        // G2 Retry-After: binding wait is the MAX of every hint,
        // capped 3600 -- first/short hint resent into the limit.
        check(ProviderProtocol.EmbeddedRetryAfterSeconds(J(
                  "{\"error\":{\"retry_after\":5}," +
                  "\"retry_after_seconds\":90}")) == 90,
            "net0437d27 retry: embedded max of error+root");
        check(ProviderProtocol.EmbeddedRetryAfterSeconds(J(
                  "{\"error\":{\"retry_after\":5,\"details\":[" +
                  "{\"retryDelay\":\"120s\"}]}}")) == 120,
            "net0437d27 retry: embedded max numeric vs retryDelay");
        check(ProviderProtocol.EmbeddedRetryAfterSeconds(J(
                  "{\"error\":{\"retry_after_ms\":90000," +
                  "\"retry_after\":5}}")) == 90,
            "net0437d27 retry: embedded max ms vs seconds");
        check(ProviderProtocol.EmbeddedRetryAfterSeconds(J(
                  "{\"error\":{\"retry_after\":99999}}")) == 3600,
            "net0437d27 retry guard: embedded capped 3600");
        check(ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"retry_after\":5,\"retry_after_ms\":90000}") == 90,
            "net0437d27 retry: body max seconds vs ms");
        check(ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"retry_after\":5,\"retryDelay\":\"2m\"}") == 120,
            "net0437d27 retry: body max numeric vs retryDelay");
        check(ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"retry_after\":99999}") == 3600,
            "net0437d27 retry guard: body capped 3600");
        check(ProviderProtocol.MaxRetryAfterSeconds(5,
                  "{\"error\":{\"retry_after\":90}}") == 90,
            "net0437d27 retry: header 5 vs body 90 takes max");
        check(ProviderProtocol.MaxRetryAfterSeconds(90,
                  "{\"error\":{\"retry_after\":5}}") == 90,
            "net0437d27 retry: header 90 vs body 5 takes max");
        check(ProviderProtocol.MaxRetryAfterSeconds(5,
                  "{\"error\":{\"retry_after\":99999}}") == 3600,
            "net0437d27 retry guard: mapped capped 3600");

        // G3 Ask scope: adjective imperative, ability question to
        // the assistant, and negation scoping another verb must
        // redirect; genuine how-to / negated build must not.
        check(AgentModePolicy.AskBuildRedirect(
                  "Build sales database") != null,
            "net0437d27 ask: Build sales database redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Create monthly sales table") != null,
            "net0437d27 ask: Create monthly sales table redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Can you build a database for sales?") != null,
            "net0437d27 ask: can-you-build redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Could you create a table?") != null,
            "net0437d27 ask: could-you-create redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "آیا می‌توانی یک دیتابیس بسازی؟") != null,
            "net0437d27 ask: آیا می‌توانی بسازی redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Do not explain, build a database") != null,
            "net0437d27 ask: negation on explain does not swallow build");
        check(AgentModePolicy.AskBuildRedirect(
                  "How do I build a database?") == null,
            "net0437d27 ask guard: how-to answered");
        check(AgentModePolicy.AskBuildRedirect(
                  "Can I build a database in Excel?") == null,
            "net0437d27 ask guard: can-I answered");
        check(AgentModePolicy.AskBuildRedirect(
                  "آیا می‌توانم دیتابیس بسازم؟") == null,
            "net0437d27 ask guard: آیا می‌توانم answered");
        check(AgentModePolicy.AskBuildRedirect(
                  "Do not build a database; explain sorting") == null,
            "net0437d27 ask guard: negated build answered");
        check(AgentModePolicy.AskBuildRedirect(
                  "Explain how sales databases work") == null,
            "net0437d27 ask guard: explain topic answered");

        // G4 LogRedactor: XML element bodies and JSON-escaped
        // keys kept secret values verbatim.
        string xml = LogRedactor.Redact(
            "<error><password>Hunter2xyz</password></error>");
        check(!xml.Contains("Hunter2xyz") &&
              xml.Contains("<password><redacted></password>"),
            "net0437d27 redact: XML password element removed");
        string xmlKey = LogRedactor.Redact(
            "<api-key>KeyValue123</api-key> failed");
        check(!xmlKey.Contains("KeyValue123"),
            "net0437d27 redact: XML api-key element removed");
        string xmlAttr = LogRedactor.Redact(
            "<config token=\"TokValue99\"/>");
        check(!xmlAttr.Contains("TokValue99"),
            "net0437d27 redact guard: XML token attribute removed");
        string esc = LogRedactor.Redact(
            "{\\\"password\\\":\\\"Hunter2xyz\\\"}");
        check(!esc.Contains("Hunter2xyz"),
            "net0437d27 redact: escaped JSON password removed");
        string escKey = LogRedactor.Redact(
            "{\\\"api_key\\\": \\\"KeyValue123\\\"}");
        check(!escKey.Contains("KeyValue123"),
            "net0437d27 redact: escaped JSON api_key removed");
        check(LogRedactor.Redact("<passwordless>enabled</passwordless>")
                  .Contains("enabled"),
            "net0437d27 redact guard: passwordless element kept");
        check(LogRedactor.Redact("<name>sales</name>")
                  .Contains("sales"),
            "net0437d27 redact guard: ordinary XML kept");

        // G5 insufficient_quota: pretty-printed (newline after
        // colon) and error_code key read as refill 429, burning
        // counted attempts instead of payment verdict.
        check(ProviderProtocol.BodyHasQuotaCode(
            "{\n  \"error\": {\n    \"code\":\n" +
            "      \"insufficient_quota\"\n  }\n}"),
            "net0437d27 quota: pretty insufficient_quota is payment");
        check(ProviderProtocol.BodyHasQuotaCode(
            "{\"error\":{\"error_code\":\"insufficient_quota\"}}"),
            "net0437d27 quota: error_code insufficient_quota is payment");
        check(!ProviderProtocol.BodyHasQuotaCode(
            "{\"error\":{\"message\":\"insufficient_quota mentioned\"}}"),
            "net0437d27 quota guard: prose mention stays rate limit");
    }
}
