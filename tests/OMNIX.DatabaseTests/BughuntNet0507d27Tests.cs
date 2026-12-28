using System;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers bug-hunt lane (2026-12-27 05:07): backlog settings
// numeric-string/float enum Normalize, preview redaction
// hyphenated/auth/session/nested-string, Gemini usage; fresh
// quota-code shapes, Ask polite/want imperatives, log auth/session.
public static class BughuntNet0507d27Tests
{
    private static JObject J(string json) { return JObject.Parse(json); }

    private static int Norm(string json, string field)
    {
        var settings = J(json);
        SettingsMerge.NormalizeStructuralSafetyFields(settings);
        return settings[field].Value<int>();
    }

    public static void Run(Action<bool, string> check)
    {
        // G1 settings enum Normalize: numeric-string ("2") and
        // integral-float (2.0) enum values are the same choice
        // TryInt already parses in merges; Normalize read them
        // unparseable and fail-closed OVER the user's choice
        // (AskBeforeSending->LocalOnly, Plan->Ask lock-in,
        // Edit->Ask, Vision Yes->No). Out-of-range/fractional
        // forms must still fail closed.
        check(Norm("{\"Privacy\":\"2\"}", "Privacy") == 2,
            "net0507d27 settings: Privacy \"2\" stays AskBeforeSending");
        check(Norm("{\"Privacy\":2.0}", "Privacy") == 2,
            "net0507d27 settings: Privacy 2.0 stays AskBeforeSending");
        check(Norm("{\"AgentMode\":\"0\"}", "AgentMode") == 0,
            "net0507d27 settings: AgentMode \"0\" stays Plan");
        check(Norm("{\"AgentMode\":0.0}", "AgentMode") == 0,
            "net0507d27 settings: AgentMode 0.0 stays Plan");
        check(Norm("{\"AgentMode\":\"2\"}", "AgentMode") == 2,
            "net0507d27 settings: AgentMode \"2\" stays Edit");
        check(Norm("{\"VisionOverride\":\"1\"}", "VisionOverride") == 1,
            "net0507d27 settings: VisionOverride \"1\" stays Yes");
        check(Norm("{\"VisionOverride\":1.0}", "VisionOverride") == 1,
            "net0507d27 settings: VisionOverride 1.0 stays Yes");
        check(Norm("{\"Privacy\":{\"value\":\"2\"}}", "Privacy") == 2,
            "net0507d27 settings: wrapped Privacy \"2\" stays Ask");
        check(Norm("{\"Privacy\":\"99\"}", "Privacy") == 0,
            "net0507d27 settings guard: Privacy \"99\" fails closed");
        check(Norm("{\"AgentMode\":99.0}", "AgentMode") == 1,
            "net0507d27 settings guard: AgentMode 99.0 fails closed");
        check(Norm("{\"Privacy\":1.5}", "Privacy") == 0,
            "net0507d27 settings guard: Privacy 1.5 fails closed");
        check(Norm("{\"AgentMode\":\"1.5\"}", "AgentMode") == 1,
            "net0507d27 settings guard: AgentMode \"1.5\" fails closed");
        check(Norm("{\"Privacy\":\"-1\"}", "Privacy") == 0,
            "net0507d27 settings guard: Privacy \"-1\" fails closed");

        // G2 preview redaction: hyphenated secret names
        // (api-key/private-key/pass-word), bare auth/session
        // segments, and secrets nested inside a JSON string
        // value leaked into the journalled preview.
        var preview = J(
            "{\"api-key\":\"KeyValue123\",\"x-api-key\":\"KeyValue456\"," +
            "\"private-key\":\"PrivValue123\",\"pass-word\":\"PassValue123\"," +
            "\"auth\":\"AuthValue123\",\"x-auth\":\"AuthValue456\"," +
            "\"session\":\"SessValue123\",\"session_id\":\"SessValue456\"," +
            "\"note\":\"{\\\"password\\\":\\\"NestValue123\\\"}\"," +
            "\"headers\":\"Authorization: Bearer BearValue123456\"," +
            "\"author\":\"Ali\",\"monkey\":\"banana\",\"sheet\":\"Sales\"}");
        LogRedactor.RedactPreviewSecrets(preview);
        string shown = preview.ToString(
            Newtonsoft.Json.Formatting.None);
        check(!shown.Contains("KeyValue123") &&
              !shown.Contains("KeyValue456"),
            "net0507d27 preview: hyphenated api-key redacted");
        check(!shown.Contains("PrivValue123") &&
              !shown.Contains("PassValue123"),
            "net0507d27 preview: private-key/pass-word redacted");
        check(!shown.Contains("AuthValue123") &&
              !shown.Contains("AuthValue456"),
            "net0507d27 preview: bare auth segment redacted");
        check(!shown.Contains("SessValue123") &&
              !shown.Contains("SessValue456"),
            "net0507d27 preview: session/session_id redacted");
        check(!shown.Contains("NestValue123"),
            "net0507d27 preview: nested JSON string secret redacted");
        check(!shown.Contains("BearValue123456"),
            "net0507d27 preview: bearer in string value redacted");
        check(shown.Contains("Ali") && shown.Contains("banana") &&
              shown.Contains("Sales"),
            "net0507d27 preview guard: author/monkey/sheet kept");

        // G3 Gemini Interactions usage: usage.total_input_tokens
        // + total_tool_use_tokens is prompt spend and
        // total_output_tokens + total_thought_tokens is
        // completion spend (cached is a subset, never added);
        // unread, the whole call reported zero.
        int? p, c;
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"total_input_tokens\":17," +
            "\"total_output_tokens\":28,\"total_thought_tokens\":222," +
            "\"total_cached_tokens\":5,\"total_tool_use_tokens\":0," +
            "\"total_tokens\":267}}"), out p, out c);
        check(p == 17 && c == 250,
            "net0507d27 gemini: interactions input/output+thought");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"total_input_tokens\":14," +
            "\"total_output_tokens\":326,\"total_tool_use_tokens\":420," +
            "\"total_tokens\":760}}"), out p, out c);
        check(p == 434 && c == 326,
            "net0507d27 gemini: interactions input+tool_use");
        ProviderProtocol.ExtractUsage(J(
            "{\"usage\":{\"totalInputTokens\":10," +
            "\"totalOutputTokens\":20,\"totalThoughtTokens\":3," +
            "\"totalToolUseTokens\":2,\"totalTokens\":35}}"),
            out p, out c);
        check(p == 12 && c == 23,
            "net0507d27 gemini: interactions camelCase usage");
        ProviderProtocol.ExtractUsage(J(
            "{\"usageMetadata\":{\"promptTokenCount\":100," +
            "\"candidatesTokenCount\":50,\"thoughtsTokenCount\":20," +
            "\"totalTokenCount\":170}}"), out p, out c);
        check(p == 100 && c == 70,
            "net0507d27 gemini guard: usageMetadata unchanged");

        // G4 quota verdict shapes: bare-string error, status/
        // reason fields, hyphen/space/unicode-escaped code
        // spellings and billing_error/insufficient_funds read
        // as refill 429 and burned counted attempts.
        check(ProviderProtocol.BodyHasQuotaCode(
            "{\"error\":\"insufficient_quota\"}"),
            "net0507d27 quota: bare error string is payment");
        check(ProviderProtocol.BodyHasQuotaCode(
            "{\"error\":{\"status\":\"insufficient_quota\"}}"),
            "net0507d27 quota: status field is payment");
        check(ProviderProtocol.BodyHasQuotaCode(
            "{\"error\":{\"reason\":\"insufficient_quota\"}}"),
            "net0507d27 quota: reason field is payment");
        check(ProviderProtocol.BodyHasQuotaCode(
            "{\"error\":{\"code\":\"insufficient-quota\"}}"),
            "net0507d27 quota: hyphenated code is payment");
        check(ProviderProtocol.BodyHasQuotaCode(
            "{\"error\":{\"code\":\"insufficient quota\"}}"),
            "net0507d27 quota: spaced code is payment");
        check(ProviderProtocol.BodyHasQuotaCode(
            "{\"error\":{\"code\":\"insufficient\\u005fquota\"}}"),
            "net0507d27 quota: unicode-escaped code is payment");
        check(ProviderProtocol.BodyHasQuotaCode(
            "{\"error\":{\"type\":\"billing_error\"}}"),
            "net0507d27 quota: billing_error type is payment");
        check(ProviderProtocol.BodyHasQuotaCode(
            "{\"error\":{\"code\":\"insufficient_funds\"}}"),
            "net0507d27 quota: insufficient_funds is payment");
        check(!ProviderProtocol.BodyHasQuotaCode(
            "{\"error\":{\"message\":\"insufficient_quota mentioned\"}}"),
            "net0507d27 quota guard: prose mention stays rate limit");
        check(!ProviderProtocol.BodyHasQuotaCode(
            "{\"error\":{\"code\":\"rate_limit_exceeded\"}}"),
            "net0507d27 quota guard: rate limit code stays refill");

        // G5 Ask scope: polite/want imperatives are the same
        // build request; wanting to build oneself is a question.
        check(AgentModePolicy.AskBuildRedirect(
                  "Please build a sales database") != null,
            "net0507d27 ask: please-build redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "I want you to build a database") != null,
            "net0507d27 ask: want-you-to-build redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Would you create a table for sales?") != null,
            "net0507d27 ask: would-you-create redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "Build me a sales table") != null,
            "net0507d27 ask: build-me redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "برایم یک جدول فروش بساز") != null,
            "net0507d27 ask: برایم جدول بساز redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "می‌خواهم یک دیتابیس بسازی") != null,
            "net0507d27 ask: می‌خواهم بسازی redirects");
        check(AgentModePolicy.AskBuildRedirect(
                  "I want to build a database, how do I start?") == null,
            "net0507d27 ask guard: want-to-build question answered");
        check(AgentModePolicy.AskBuildRedirect(
                  "می‌خواهم یک جدول بسازم، چطور شروع کنم؟") == null,
            "net0507d27 ask guard: می‌خواهم بسازم answered");

        // G6 LogRedactor: bare auth/session assignments leaked.
        check(!LogRedactor.Redact("auth=AuthValue12345 failed")
                  .Contains("AuthValue12345"),
            "net0507d27 redact: bare auth assignment removed");
        check(!LogRedactor.Redact(
                  "{\"auth\":\"AuthValue12345\"}")
                  .Contains("AuthValue12345"),
            "net0507d27 redact: JSON auth removed");
        check(!LogRedactor.Redact("session=SessValue12345 expired")
                  .Contains("SessValue12345"),
            "net0507d27 redact: bare session assignment removed");
        check(LogRedactor.Redact("author=Ali sheet=Sales")
                  .Contains("Ali"),
            "net0507d27 redact guard: author kept");
    }
}
