using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-26 01:07):
// backlog first (net2037 HF catalog + 2x net2137 full-suite
// FAILs from the ui lane: HF contract present in this tree,
// the two net2137 source strings were stale after the
// MaxTokensParamMemory refactor), then fresh adjacent hunt
// (provider/engine suffixes, files/threads/evals pastes,
// stream-complete verdicts, budget/session-expired types,
// consult-only Ask, tgp_v1/pa- key shapes, earprint headers,
// telemetry-off merge, frontier-model switch, 0.00 stream
// placeholder, tab-slash html). Mocked shapes only.
public static class BughuntNet0107d26Tests
{
    private static int IntVal(JToken token)
    {
        return token != null && token.Type == JTokenType.Integer
            ? (int)token : -999;
    }

    public static void Run(Action<bool, string> check)
    {
        // G1: "<dialect>-provider/-engine/-runtime/-driver/
        // -wrapper/-channel" and claude/gemini-vertex-ai
        // compounds fell through to OpenAI.
        check(ProviderProtocol.ParseMode("anthropic-provider") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("claude-engine") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("messages-runtime") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-driver") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("vertex-wrapper") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("google-channel") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("claude-vertex-ai") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("gemini-vertex-ai") ==
                  CustomApiMode.Gemini,
            "net0107d26 ParseMode: provider/engine/vertex-ai mapped");
        check(ProviderProtocol.ParseMode("openai-provider") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("provider") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("engine") ==
                  CustomApiMode.OpenAi,
            "net0107d26 ParseMode: openai-provider unchanged (guard)");

        // G2: pasted same-dialect sub-endpoints kept as base.
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/files",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/files/file_1",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/threads/thr_1/messages",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/evals/eval_1/runs",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/api_keys",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/invites/inv_1",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1beta/models/g-1:streamGenerateVideos",
                  CustomApiMode.Gemini) ==
                  "https://api.example.com/v1beta",
            "net0107d26 base: files/threads/evals stripped");
        check(ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/evals/eval_1/runs",
                  CustomApiMode.Anthropic) ==
                  "https://api.example.com/v1/evals/eval_1/runs" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://api.example.com/v1/api_keys",
                  CustomApiMode.OpenAi) ==
                  "https://api.example.com/v1/api_keys" &&
              ProviderProtocol.NormalizeBaseUrlForMode(
                  "https://proxy.example.com/team/v1",
                  CustomApiMode.OpenAi) ==
                  "https://proxy.example.com/team/v1",
            "net0107d26 base: wrong-mode/proxy unchanged (guard)");

        // G3: stream/inference/session-complete, exhausted,
        // harassment/self-harm-blocked, backend/host-down
        // verdicts; rendering/transcribing placeholders.
        check(ProviderProtocol.NormalizeFinishReason("stream_complete") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("inference_complete") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("session_complete") ==
                  ProviderProtocol.FinishStop &&
              ProviderProtocol.NormalizeFinishReason("context_exhausted") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("token_exhausted") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("budget_exhausted") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("harassment_blocked") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("self_harm_blocked") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("backend_down") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("endpoint_unavailable") ==
                  ProviderProtocol.FinishError,
            "net0107d26 finish: stream-complete/exhausted/blocked");
        check(ProviderProtocol.NormalizeFinishReason("rendering") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("transcribing") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("summarizing") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("translating") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("warming_up") ==
                  null &&
              ProviderProtocol.NormalizeFinishReason("banana") ==
                  "banana",
            "net0107d26 finish: rendering placeholder/unknown (guard)");

        // G4: failure_kind/fault_kind/error_category/
        // upstream_status_code keys, daily-quota, budget/
        // prepaid-depleted, endpoint-overloaded/gpu, revoked/
        // session-expired, ip/model-access-denied types.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"failure_kind\":\"daily_quota_exceeded\"}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"fault_kind\":\"budget_exceeded\"}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"error_category\":\"prepaid_balance_exhausted\"}}")) == 402 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"endpoint_overloaded\"}}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"gpu_unavailable\"}}")) == 503 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"api_key_revoked\"}}")) == 401 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"session_expired\"}}")) == 401 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"ip_not_allowed\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"model_access_denied\"}}")) == 403 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"upstream_status_code\":429}}")) == 429 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"provider_status_code\":402}}")) == 402,
            "net0107d26 embedded: failure-kind/budget/revoked classified");
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{}}")) == null &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"choices\":[{\"message\":{\"content\":\"hi\"}}]}")) &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"rate_limit_exceeded\"}}")) == 429,
            "net0107d26 embedded: empty/clean unchanged (guard)");

        // G5: more Ask synonyms loosened to Plan.
        check(AgentModePolicy.Parse("consult only") == AgentMode.Ask &&
              AgentModePolicy.Parse("suggest only") == AgentMode.Ask &&
              AgentModePolicy.Parse("recommend only") == AgentMode.Ask &&
              AgentModePolicy.Parse("analyze only") == AgentMode.Ask &&
              AgentModePolicy.Parse("review only") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط پیشنهاد") == AgentMode.Ask &&
              AgentModePolicy.Parse("فقط راهنمایی کن") == AgentMode.Ask,
            "net0107d26 mode parse: consult/suggest/fa stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit &&
              AgentModePolicy.Parse("apply") == AgentMode.Plan,
            "net0107d26 mode parse: plan/full/apply unchanged (guard)");

        // G6: credential segment names cloudflare/heroku/
        // supabase/firebase passwords and key-like
        // tgp_v1_/pa-/gloas- segments leaked into labels.
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/cloudflare-password/SECRET1/v1")
                  .Contains("SECRET1") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/heroku-password/SECRET2/v1")
                  .Contains("SECRET2") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/supabase-password/SECRET3/v1")
                  .Contains("SECRET3") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/firebase-password/SECRET4/v1")
                  .Contains("SECRET4") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/tgp_v1_SECRET5/v1")
                  .Contains("SECRET5") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/pa-SECRET6XYZ123/v1")
                  .Contains("SECRET6") &&
              !ProviderProtocol.DestinationPathLabel(
                  "https://host.example/gloas-SECRET7/v1")
                  .Contains("SECRET7"),
            "net0107d26 label: cloudflare-password/tgp_v1_ masked");
        check(ProviderProtocol.DestinationPathLabel(
                  "https://host.example/cloudflare/v1")
                  .Contains("cloudflare") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/heroku/v1")
                  .Contains("heroku") &&
              ProviderProtocol.DestinationPathLabel(
                  "https://host.example/pa-team/v1")
                  .Contains("pa-team"),
            "net0107d26 label: benign segments unchanged (guard)");

        // G7: extra-header biometric names earprint/handprint/
        // veinprint/ecg/brainwave and email-verification-link/
        // account-activation-link/two-factor-code compounds.
        check(!ProviderProtocol.IsValidExtraHeaderName("X-Earprint") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Handprint") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Veinprint") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Ecg") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-Brainwave") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Email-Verification-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Account-Activation-Link") &&
              !ProviderProtocol.IsValidExtraHeaderName(
                  "X-Two-Factor-Code") &&
              !ProviderProtocol.IsValidExtraHeaderName("X-2fa-Code"),
            "net0107d26 header: earprint/verification-link blocked");
        check(ProviderProtocol.IsValidExtraHeaderName(
                  "X-Verification-Region") &&
              ProviderProtocol.IsValidExtraHeaderName(
                  "X-Two-Factor-Region") &&
              ProviderProtocol.IsValidExtraHeaderName("X-Trace-Id"),
            "net0107d26 header: verification-region unchanged (guard)");

        // G8: merge synonyms no-telemetry/tracking-off/
        // do-not-track privacy, approve-before-cloud,
        // reply-only/no-meddling/consult-only Ask, vision
        // screenshot-off/no-screenshot/capture-blocked.
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"no-telemetry\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"tracking-off\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":2}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse("{\"Privacy\":\"do-not-track\"}"))
                  ["Privacy"]) == 0 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"Privacy\":0}"),
                  JObject.Parse("{\"Privacy\":1}"),
                  JObject.Parse(
                      "{\"Privacy\":\"approve-before-cloud\"}"))
                  ["Privacy"]) == 2,
            "net0107d26 merge: no-telemetry/do-not-track wins");
        check(IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"reply-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"no-meddling\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"AgentMode\":2}"),
                  JObject.Parse("{\"AgentMode\":\"consult-only\"}"),
                  JObject.Parse("{\"AgentMode\":0}"))
                  ["AgentMode"]) == 1 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"screenshot-off\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"no-screenshot\"}"))
                  ["VisionOverride"]) == 2 &&
              IntVal(SettingsMerge.MergeSettings(
                  JObject.Parse("{\"VisionOverride\":0}"),
                  JObject.Parse("{\"VisionOverride\":1}"),
                  JObject.Parse(
                      "{\"VisionOverride\":\"capture-blocked\"}"))
                  ["VisionOverride"]) == 2,
            "net0107d26 merge: reply-only Ask, vision blocked");

        // G9: switch-provider advice variants missed
        // (selected model must stay, no switch dialog).
        check(ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a more powerful model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a frontier model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a superior model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Try a top-tier model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Use a state-of-the-art model") &&
              ActivityMonitorGuard.IsForbiddenSwitchText(
                  "مدل قدرتمندتر استفاده کن"),
            "net0107d26 switch: powerful/frontier-model caught");
        check(!ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Switch to Plan mode") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Waiting for model") &&
              !ActivityMonitorGuard.IsForbiddenSwitchText(
                  "Latest response received"),
            "net0107d26 switch: plan-mode/waiting clean (guard)");

        // G10: streaming placeholder tool args ("0.00",
        // "\"0.0\"", "'{}'", "\"undefined\"", NaN) counted
        // as complete beside a nameless real-args half.
        {
            var halves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_1", Name = "omnix_tool",
                    Arguments = "0.00"
                },
                new ProviderProtocol.ToolCallParts
                {
                    Id = null, Name = null,
                    Arguments = "{\"tool\":\"read\",\"args\":{}}"
                }
            };
            var merged = ProviderProtocol.MergeUnlinkedToolHalves(halves);
            check(merged.Count == 1 &&
                  merged[0].Name == "omnix_tool" &&
                  merged[0].Arguments.Contains("\"read\""),
                "net0107d26 stream: 0.00 placeholder merges");
            var quotedHalves = new List<ProviderProtocol.ToolCallParts>
            {
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = "omnix_tool",
                    Arguments = "\"undefined\""
                },
                new ProviderProtocol.ToolCallParts
                {
                    Id = "call_2", Name = null,
                    Arguments = "{\"tool\":\"write\",\"args\":{}}"
                }
            };
            var mergedQuoted =
                ProviderProtocol.MergeUnlinkedToolHalves(quotedHalves);
            check(mergedQuoted.Count == 1 &&
                  mergedQuoted[0].Arguments.Contains("\"write\""),
                "net0107d26 stream: quoted-undefined placeholder merges");
        }

        // G11: tab-slashed, ZWJ/soft-hyphen-prefixed and
        // NBSP-suffixed HTML media types missed.
        check(ProviderProtocol.IsHtmlContentType(
                  "text\t/\thtml; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "\u200Dtext/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "\u00ADtext/html; charset=utf-8") &&
              ProviderProtocol.IsHtmlContentType(
                  "text/html\u00A0; charset=utf-8"),
            "net0107d26 html: tab-slash/ZWJ/NBSP detected");
        check(!ProviderProtocol.IsHtmlContentType(
                  "application\t/\tjson; charset=utf-8") &&
              !ProviderProtocol.IsHtmlContentType(
                  "\u200Dapplication/json; charset=utf-8"),
            "net0107d26 html: tab-slash json unchanged (guard)");
    }
}
