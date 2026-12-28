using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;

// Providers bug-hunt lane (2026-12-27 07:07): backlog --
// usage short shape {input,output}/{prompt,completion}/
// {in,out}, preview+log dsn/salt/webhook redaction with
// salted/webhook_url guards, Ask move/group/pivot + fa
// جابه‌جا/گروه‌بندی/دسته‌بندی, HTTP 507/526 deterministic.
public static class BughuntNet0707d27Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }

    public static void Run(Action<bool, string> check)
    {
        // G1 usage short/abbreviated shape under usage was
        // missed entirely (only *_tokens / tokens{input}
        // spellings read), reporting the spend as zero.
        int? p, c;
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"input\":120,\"output\":45}}"),
            out p, out c);
        check(p == 120 && c == 45,
            "net0707d27 usage: short usage{input,output} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"prompt\":80,\"completion\":20}}"),
            out p, out c);
        check(p == 80 && c == 20,
            "net0707d27 usage: short usage{prompt,completion} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"in\":60,\"out\":15}}"),
            out p, out c);
        check(p == 60 && c == 15,
            "net0707d27 usage: abbreviated usage{in,out} read");
        ProviderProtocol.ExtractUsage(J(
            "{\"response\":{\"usage\":{\"input\":33," +
            "\"output\":11}}}"), out p, out c);
        check(p == 33 && c == 11,
            "net0707d27 usage: response.usage short shape read");
        // Guards: lookalikes are not token counts.
        ProviderProtocol.ExtractUsage(J(
            "{\"input\":999,\"output\":999}"), out p, out c);
        check(p == null && c == null,
            "net0707d27 usage guard: bare top-level input/output ignored");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"input\":\"hello\"," +
            "\"output\":\"world\"}}"), out p, out c);
        check(p == null && c == null,
            "net0707d27 usage guard: non-numeric short shape rejected");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"prompt_tokens\":10,\"input\":999," +
            "\"completion_tokens\":5,\"output\":999}}"),
            out p, out c);
        check(p == 10 && c == 5,
            "net0707d27 usage guard: canonical tokens win over short");

        // G2 preview names dsn/salt/webhook leaked; segment
        // guards keep salted/webhook_url public values.
        var preview = J(
            "{\"dsn\":\"postgres://u:" + "DsnPass123@db.internal/x\"," +
            "\"sentry_dsn\":\"https://SentryKey123@o1.ingest.io/2\"," +
            "\"salt\":\"SaltValue123\"," +
            "\"password_salt\":\"PwSalt12345\"," +
            "\"webhook\":\"https://hooks.example.com/T1/B2/HookSecret123\"," +
            "\"salted\":\"peanuts\"," +
            "\"webhook_url\":\"https://example.com/hook\"," +
            "\"sheet\":\"Sales\"}");
        LogRedactor.RedactPreviewSecrets(preview);
        string shown = preview.ToString(
            Newtonsoft.Json.Formatting.None);
        check(!shown.Contains("DsnPass123") &&
              !shown.Contains("SentryKey123"),
            "net0707d27 preview: dsn/sentry_dsn redacted");
        check(!shown.Contains("SaltValue123") &&
              !shown.Contains("PwSalt12345"),
            "net0707d27 preview: salt/password_salt redacted");
        check(!shown.Contains("HookSecret123"),
            "net0707d27 preview: bare webhook redacted");
        check(shown.Contains("peanuts") &&
              shown.Contains("https://example.com/hook") &&
              shown.Contains("Sales"),
            "net0707d27 preview guard: salted/webhook_url stay");

        // G2b preview plain-string + log parity (no other
        // marker in the string to trigger Redact).
        var note = J(
            "{\"note\":\"dsn=DsnNote123 salt=SaltNote123 " +
            "webhook=HookNote123\"," +
            "\"plain\":\"meeting at noon\"}");
        LogRedactor.RedactPreviewSecrets(note);
        string noteShown = note.ToString(
            Newtonsoft.Json.Formatting.None);
        check(!noteShown.Contains("DsnNote123") &&
              !noteShown.Contains("SaltNote123") &&
              !noteShown.Contains("HookNote123"),
            "net0707d27 preview string: dsn/salt/webhook redacted");
        check(noteShown.Contains("meeting at noon"),
            "net0707d27 preview string guard: plain note stays");
        string log = LogRedactor.Redact(
            "dsn=DsnLog123 salt=SaltLog123 " +
            "webhook=HookLog123 db_salt=DbSaltLog123 " +
            "salted=peanuts webhook_url=https://example.com/hook");
        check(!log.Contains("DsnLog123") &&
              !log.Contains("SaltLog123") &&
              !log.Contains("HookLog123") &&
              !log.Contains("DbSaltLog123"),
            "net0707d27 log: dsn/salt/webhook/db_salt redacted");
        check(log.Contains("salted=peanuts") &&
              log.Contains("webhook_url=https://example.com/hook"),
            "net0707d27 log guard: salted/webhook_url stay");

        // G3 Ask scope: move/group/pivot imperatives + fa
        // equivalents bypassed the redirect.
        check(AgentModePolicy.AskBuildRedirect(
                  "Move this sheet to the end") != null,
            "net0707d27 ask: move this sheet redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Move rows 5 to 9 down") != null,
            "net0707d27 ask: move rows redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Group the rows by region") != null,
            "net0707d27 ask: group the rows redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Group rows by month") != null,
            "net0707d27 ask: group rows redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Make a pivot table from this data") != null,
            "net0707d27 ask: make a pivot table redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Pivot this table by city") != null,
            "net0707d27 ask: pivot this table redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "این شیت را جابه‌جا کن") != null,
            "net0707d27 ask: fa جابه‌جا کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "ردیف‌ها را گروه‌بندی کن") != null,
            "net0707d27 ask: fa گروه‌بندی کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "داده‌ها را دسته‌بندی کن") != null,
            "net0707d27 ask: fa دسته‌بندی کن redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "How do I move rows in Excel?") == null,
            "net0707d27 ask guard: how to move stays Q&A");
        check(AgentModePolicy.AskBuildRedirect(
                  "Explain how pivot tables work") == null,
            "net0707d27 ask guard: explain pivot stays Q&A");
        check(AgentModePolicy.AskBuildRedirect(
                  "چطور ردیف‌ها را گروه‌بندی کنم؟") == null,
            "net0707d27 ask guard: fa چطور گروه‌بندی stays Q&A");

        // G4 HTTP 507 (insufficient storage) and 526
        // (invalid origin SSL certificate) are deterministic:
        // resending the same heavy request cannot heal them,
        // so they must surface exactly, not retry as
        // provider_unavailable (and never switch provider).
        check(ProviderProtocol.CategoryForHttpStatus(507) ==
              "provider_http_error",
            "net0707d27 http: 507 deterministic, not retryable");
        check(ProviderProtocol.CategoryForHttpStatus(526) ==
              "provider_http_error",
            "net0707d27 http: 526 deterministic, not retryable");
        check(ProviderProtocol.CategoryForHttpStatus(503) ==
              "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(529) ==
              "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(500) ==
              "provider_unavailable",
            "net0707d27 http guard: 500/503/529 stay retryable");
    }
}
