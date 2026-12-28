using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.Errors;
using OMNIX.Core.Settings;
using System;
using System.IO;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Tools;

// Provider/agent/settings fresh hunt (net1237, 2026-12-24 12:37).
// Mocked/source shapes only; no live provider, no real Windows.
public static class BughuntNet1237Tests
{
    private static string ReadSource(params string[] parts)
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            string candidate = cwd;
            foreach (string part in parts)
                candidate = Path.Combine(candidate, part);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
            cwd = Path.GetDirectoryName(cwd);
        }
        return "";
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Retry gate must match the transport_phase field exactly:
        //    a lookalike value ("pre_send_but_billed") or a suffixed
        //    field name must never earn a resend of a possibly-billed
        //    turn (fail closed, like the exact-category decision).
        {
            check(ProviderProtocol.HasExactDetailField(
                    "Provider=X; category=transport_failure; " +
                    "transport_phase=pre_send; exception=SocketException",
                    "transport_phase", "pre_send"),
                "net1237: exact pre_send field matches");
            check(!ProviderProtocol.HasExactDetailField(
                    "Provider=X; transport_phase=pre_send_but_billed; " +
                    "exception=SocketException",
                    "transport_phase", "pre_send"),
                "net1237: pre_send lookalike value does not match");
            check(!ProviderProtocol.HasExactDetailField(
                    "Provider=X; x_transport_phase=pre_send; " +
                    "exception=SocketException",
                    "transport_phase", "pre_send"),
                "net1237: suffixed field name does not match");
            check(!ProviderProtocol.HasExactDetailField(
                    "Provider=X; transport_phase=uncertain; " +
                    "note=transport_phase=pre_send",
                    "transport_phase", "pre_send"),
                "net1237: nested note field does not match");
            check(ProviderProtocol.ProviderCategory(
                    "Provider=X; note=category=payment_required; " +
                    "category=provider_unavailable") ==
                    "provider_unavailable",
                "net1237: nested category does not beat real field");
            check(ProviderProtocol.ProviderCategory(
                    "Provider=X; x_category=payment_required") == "",
                "net1237: suffixed category field ignored");
            check(ProviderProtocol.RetryAfterSecondsFromDetails(
                    "Provider=X; category=rate_limit_or_quota; " +
                    "retry_after_seconds=45x") == -1,
                "net1237: retry_after with junk suffix rejected");
            check(ProviderProtocol.RetryAfterSecondsFromDetails(
                    "Provider=X; x_retry_after_seconds=9999; " +
                    "retry_after_seconds=7") == 7,
                "net1237: suffixed retry_after field ignored");
            string resilience = ReadSource("src", "OMNIX.Core",
                "AiGateway", "Resilience.cs");
            check(resilience.Contains("HasExactDetailField") &&
                  !resilience.Contains("IndexOf(\"transport_phase=pre_send\""),
                "net1237: retry gate uses exact field match");
        }

        // 2. Selected model stays: terminal texts must not advise
        //    switching model/provider, and the monitor guard must
        //    flag every such wording (fa+en) if one reappears.
        {
            check(ActivityMonitorGuard.IsForbiddenSwitchText(
                    "Try again or choose another model."),
                "net1237: guard flags choose-another-model");
            check(ActivityMonitorGuard.IsForbiddenSwitchText(
                    "then resend or try another model/provider."),
                "net1237: guard flags another model/provider");
            check(ActivityMonitorGuard.IsForbiddenSwitchText(
                    "دوباره تلاش کنید یا مدل دیگری انتخاب کنید."),
                "net1237: guard flags fa another-model");
            check(ActivityMonitorGuard.IsForbiddenSwitchText(
                    "یا مدل/ارائه‌دهنده دیگری را امتحان کنید."),
                "net1237: guard flags fa another model/provider");
            check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                    DuplicateCallBreaker.TripText("write_cells", 1, 0)),
                "net1237: trip text en has no switch advice");
            check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                    DuplicateCallBreaker.TripText("write_cells", 1, 0, true)),
                "net1237: trip text fa has no switch advice");
            string gateway = ReadSource("src", "OMNIX.Core",
                "AiGateway", "AiGateway.cs");
            string executor = ReadSource("src", "OMNIX.Core",
                "Tools", "ToolExecutor.cs");
            check(!gateway.Contains("choose another model") &&
                  !gateway.Contains("another model/provider") &&
                  !gateway.Contains("مدل دیگری") &&
                  !gateway.Contains("ارائه‌دهنده دیگری") &&
                  !gateway.Contains("Try a model with") &&
                  !gateway.Contains("Try a model verified"),
                "net1237: gateway terminal texts keep selected model");
            check(!executor.Contains("choose another model") &&
                  !executor.Contains("مدل دیگری"),
                "net1237: executor terminal texts keep selected model");
        }
    }
}

// ---- Lane-side counterpart (post-freeze net lane, same cycle name,
// different checks): kept whole as BughuntNet1237LaneTests so neither side's
// checks are lost in the merge. ----

// Providers/modes/settings bug-hunt lane (2026-12-25 12:37):
// backlog (Gemini OTHER, double-encoded endpoint secret, stale
// success vs fresh 402 cooldown) + fresh hunt.
public static class BughuntNet1237LaneTests
{
    public static void Run(Action<bool, string> check)
    {
        // G1 backlog: Gemini finishReason=OTHER is "unknown reason"
        // termination, not a successful stop: partial text/tool
        // calls beside it were claimed complete. Same for the
        // cancelled/failed/aborted verdict spellings.
        check(ProviderProtocol.NormalizeFinishReason("OTHER") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("cancelled") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("canceled") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("failed") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("aborted") ==
                  ProviderProtocol.FinishError,
            "net1237 finish: OTHER/cancelled/failed/aborted are errors");
        check(ProviderProtocol.NormalizeFinishReason("STOP") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("weird_reason") ==
                  "weird_reason",
            "net1237 finish: stop/unknown label unchanged (guard)");

        // G2 backlog: double-encoded query delimiter (%253f) hid
        // the secret from the endpoint sanitiser; it persisted in
        // plaintext settings and one decode anywhere revives it.
        var settings = OmnixSettings.CreateDefaults();
        settings.CustomProvider.BaseUrl =
            "https://user:" + "pass@host.example/v1%253fkey=SECRET1";
        settings.ClampLimits();
        check(settings.CustomProvider.BaseUrl ==
                  "https://host.example/v1",
            "net1237 settings: double-encoded delimiter secret cut");
        settings.CustomProvider.BaseUrl =
            "https://host.example/v1%252523token=SECRET2";
        settings.ClampLimits();
        check(!settings.CustomProvider.BaseUrl.Contains("SECRET2"),
            "net1237 settings: triple-encoded delimiter secret cut");
        settings.CustomProvider.BaseUrl =
            "https://host.example/100%25off/v1";
        settings.ClampLimits();
        check(settings.CustomProvider.BaseUrl ==
                  "https://host.example/100%25off/v1",
            "net1237 settings: literal %25 path unchanged (guard)");

        // G3 backlog: a stale in-flight success (sent before the
        // 402 landed) cleared the fresh immediate cooldown, so
        // the next send burned another counted attempt. Sends
        // are blocked while the circuit is open, so a success
        // recorded then cannot prove quota was restored.
        var health = new ProviderHealthTracker();
        health.RecordFailure("prov", "model-a",
            ErrorCode.PROVIDER_ERROR, 300);
        check(health.IsCircuitOpen("prov", "model-a"),
            "net1237 health: 402 opens circuit (setup)");
        health.RecordSuccess("prov", "model-a", 120);
        check(health.IsCircuitOpen("prov", "model-a") &&
              health.GetRemainingCooldown("prov", "model-a") >
                  TimeSpan.Zero,
            "net1237 health: stale success keeps 402 cooldown");
        var health2 = new ProviderHealthTracker();
        health2.RecordFailure("prov", "model-a",
            ErrorCode.PROVIDER_ERROR);
        health2.RecordFailure("prov", "model-a",
            ErrorCode.PROVIDER_ERROR);
        bool thresholdOpen = health2.IsCircuitOpen("prov", "model-a");
        health2.RecordSuccess("prov", "model-a", 90);
        check(thresholdOpen &&
              !health2.IsCircuitOpen("prov", "model-a"),
            "net1237 health: probe success clears threshold circuit (guard)");

        // G4: exactly two unlinked halves with DIFFERENT ids are
        // two incomplete calls, not one: the name half decoded to
        // name+{} and executed while the real arguments (another
        // call's) were dropped.
        var incompatible = new List<ProviderProtocol.ToolCallParts>
        {
            new ProviderProtocol.ToolCallParts
                { Id = "call_a", Name = "write_to_cell",
                  Arguments = "" },
            new ProviderProtocol.ToolCallParts
                { Id = "call_b", Name = "",
                  Arguments = "{\"cell\":\"A1\"}" }
        };
        var inc = ProviderProtocol.MergeUnlinkedToolHalves(incompatible);
        check(inc.Count == 2 &&
              inc[0].Arguments == "__MALFORMED_NATIVE_TOOL_ARGUMENTS__",
            "net1237 halves: incompatible-id name half malformed");
        var compatible = new List<ProviderProtocol.ToolCallParts>
        {
            new ProviderProtocol.ToolCallParts
                { Id = "call_a", Name = "write_to_cell",
                  Arguments = "" },
            new ProviderProtocol.ToolCallParts
                { Id = "call_a", Name = "",
                  Arguments = "{\"cell\":\"A1\"}" }
        };
        var comp = ProviderProtocol.MergeUnlinkedToolHalves(compatible);
        check(comp.Count == 1 &&
              comp[0].Arguments == "{\"cell\":\"A1\"}",
            "net1237 halves: same-id halves still merge (guard)");

        // G5: extra-header blocklist matched only hyphenated
        // spellings: underscore/dot/concatenated credential and
        // framing names rode along (servers normalise _ to -).
        check(!ProviderProtocol.IsValidExtraHeaderName(
                  "Proxy_Authorization") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "Content_Length") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X_Forwarded_For") &&
              !ProviderProtocol.IsValidExtraHeaderName("api.key") &&
              !ProviderProtocol.IsValidExtraHeaderName("apikey") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-ApiKey") &&
              !ProviderProtocol.IsValidExtraHeaderName("accesstoken"),
            "net1237 headers: underscore/dot/concat credential names blocked");
        check(ProviderProtocol.IsValidExtraHeaderName("X-Monkey") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Author") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Title") &&
              ProviderProtocol.IsValidExtraHeaderName("HTTP-Referer"),
            "net1237 headers: ordinary extra headers still allowed (guard)");

        // G6: mode Parse loosened hyphen/underscore Ask spellings
        // to Plan (writes with confirmation instead of Q&A only).
        check(AgentModePolicy.Parse("ask-mode") == AgentMode.Ask &&
              AgentModePolicy.Parse("ask_mode") == AgentMode.Ask &&
              AgentModePolicy.Parse("Q & A") == AgentMode.Ask &&
              AgentModePolicy.Parse("question-and-answer") ==
                  AgentMode.Ask &&
              AgentModePolicy.Parse("full-access mode") ==
                  AgentMode.Edit,
            "net1237 mode parse: hyphen/underscore Ask variants stay Ask");
        check(AgentModePolicy.Parse("bogus") == AgentMode.Plan &&
              AgentModePolicy.Parse("2") == AgentMode.Plan &&
              AgentModePolicy.Parse("full-access") == AgentMode.Edit,
            "net1237 mode parse: bogus/numeric unchanged (guard)");

        // G7: embedded errors under the plural "errors" key or as
        // an array were invisible: a 200 {"errors":[...]} read as
        // empty response / no models, losing the 402/429 verdict.
        check(ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"errors\":[{\"code\":429,\"message\":\"slow\"}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"errors\":[{\"code\":429,\"message\":\"slow\"}]}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":[{\"code\":402,\"message\":\"pay\"}]}")) == 402,
            "net1237 embedded: errors plural/array status read");
        check(ProviderProtocol.EmbeddedRetryAfterSeconds(JObject.Parse(
                  "{\"errors\":[{\"code\":429,\"retry_after\":45}]}")) == 45,
            "net1237 embedded: errors array retry-after read");
        check(!ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"errors\":[],\"choices\":[]}")) &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"error\":[],\"choices\":[]}")),
            "net1237 embedded: empty errors array not a failure (guard)");

        // G8: content arrays with bare string parts (weak
        // gateways) dropped the text entirely.
        check(ProviderProtocol.ExtractOpenAiContent(JArray.Parse(
                  "[\"hello \",{\"type\":\"text\",\"text\":\"world\"}]")) ==
                  "hello world",
            "net1237 content: bare string part extracted");
        check(ProviderProtocol.ChunkHasPayload(JObject.Parse(
                  "{\"choices\":[{\"delta\":{\"content\":[\"hi\"]}}]}")),
            "net1237 chunk payload: bare string part counts");
        check(ProviderProtocol.ExtractOpenAiContent(JArray.Parse(
                  "[{\"type\":\"thinking\",\"text\":\"secret\"}]")) == null,
            "net1237 content: thinking part still excluded (guard)");

        // G9: Ask redirect missed bare imperatives without an
        // article ("Build database for sales").
        check(AgentModePolicy.AskBuildRedirect(
                  "Build database for sales.") != null &&
              AgentModePolicy.AskBuildRedirect(
                  "Please create table for stock.") != null,
            "net1237 ask redirect: bare imperative redirected");
        check(AgentModePolicy.AskBuildRedirect(
                  "How to build database tables?") == null &&
              AgentModePolicy.AskBuildRedirect(
                  "Do not build database; explain sorting.") == null &&
              AgentModePolicy.AskBuildRedirect(
                  "Why build database for this?") == null,
            "net1237 ask redirect: question/negation unchanged (guard)");

        // G10: settings merge privacy names with NBSP spacing or
        // a float value failed to parse and fell back to
        // local-wins, loosening the other host's LocalOnly.
        var mergedNbsp = SettingsMerge.MergeSettings(
            JObject.Parse("{\"Privacy\":2}"),
            JObject.Parse("{\"Privacy\":1}"),
            JObject.Parse("{\"Privacy\":\"Local\\u00a0only\"}"));
        check((int)mergedNbsp["Privacy"] == 0,
            "net1237 settings merge: NBSP privacy name most-restrictive");
        var mergedFloat = SettingsMerge.MergeSettings(
            JObject.Parse("{\"Privacy\":2}"),
            JObject.Parse("{\"Privacy\":1}"),
            JObject.Parse("{\"Privacy\":0.0}"));
        check((int)mergedFloat["Privacy"] == 0,
            "net1237 settings merge: float privacy value most-restrictive");

        // G11: consent path label decoded percent-encoding once:
        // a double-encoded token%253DSECRET segment showed the
        // secret in the privacy prompt.
        string label = ProviderProtocol.DestinationPathLabel(
            "https://host.example/v1/token%253DSECRET123");
        check(!label.Contains("SECRET123"),
            "net1237 label: double-encoded path secret masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/v1/TenantA") == "/v1/TenantA",
            "net1237 label: ordinary tenant path readable (guard)");

        // G12: Gemini thought flag as string "true" (weak proxy
        // re-serialisation) leaked reasoning as assistant text
        // and let a thought functionCall parse as a real call.
        var thoughtChunk = JObject.Parse(
            "{\"candidates\":[{\"content\":{\"parts\":[" +
            "{\"text\":\"secret reasoning\",\"thought\":\"true\"}," +
            "{\"text\":\"answer\"}]}}]}");
        check(ProviderProtocol.ParseGeminiText(thoughtChunk) == "answer" &&
              ProviderProtocol.ParseGeminiThoughtText(thoughtChunk) ==
                  "secret reasoning",
            "net1237 gemini: string thought flag not assistant text");
        var thoughtCall = JObject.Parse(
            "{\"candidates\":[{\"content\":{\"parts\":[" +
            "{\"thought\":\"true\",\"functionCall\":" +
            "{\"name\":\"write_to_cell\",\"args\":{}}}]}}]}");
        check(ProviderProtocol.ParseGeminiFunctionCalls(thoughtCall)
                  .Count == 0,
            "net1237 gemini: string thought call never parsed");
        var plainChunk = JObject.Parse(
            "{\"candidates\":[{\"content\":{\"parts\":[" +
            "{\"text\":\"answer\",\"thought\":false}]}}]}");
        check(ProviderProtocol.ParseGeminiText(plainChunk) == "answer",
            "net1237 gemini: plain text unchanged (guard)");

        // G13: bidi-override/control chars in persisted
        // prompt-riding settings (business locale, endpoint
        // name/model) survived ClampLimits; only the model
        // self-access path rejected them.
        var bidi = OmnixSettings.CreateDefaults();
        bidi.BusinessLocale = "Kabul\u202Eevil";
        bidi.CustomProvider.Name = "Mine\u202Eevil";
        bidi.CustomProvider.Model = "model\u0007x";
        bidi.ClampLimits();
        check(!bidi.BusinessLocale.Contains("\u202E") &&
              !bidi.CustomProvider.Name.Contains("\u202E") &&
              !bidi.CustomProvider.Model.Contains("\u0007"),
            "net1237 settings: bidi/control stripped on clamp");
        var zwnj = OmnixSettings.CreateDefaults();
        zwnj.BusinessLocale = "افغانستان؛ دری";
        zwnj.ClampLimits();
        check(zwnj.BusinessLocale == "افغانستان؛ دری",
            "net1237 settings: Persian locale unchanged (guard)");
    }
}
