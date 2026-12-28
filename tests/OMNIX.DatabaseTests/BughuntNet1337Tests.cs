using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Errors;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-25 13:37):
// backlog (plain-string reasoning_details, secret in endpoint path
// segment, SSE array missing/extra comma, event: exception label,
// ParseMode dialect synonyms, max-tokens memory key without
// userinfo) + fresh hunt. Mocked shapes only; no live calls.
public static class BughuntNet1337Tests
{
    private static List<string> Sse(string text)
    {
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(text)))
            return SseLineReader.ReadDataLines(stream,
                CancellationToken.None).ToList();
    }

    public static void Run(Action<bool, string> check)
    {
        // G1 backlog: reasoning_details as an array of plain
        // strings (and OpenRouter reasoning.summary parts) was
        // invisible: reasoning-only chunks read as no payload and
        // the monitor counted zero reasoning.
        check(ProviderProtocol.ExtractReasoningText(JObject.Parse(
                  "{\"reasoning_details\":[\"think \",\"more\"]}")) ==
                  "think more" &&
              ProviderProtocol.ExtractReasoningText(JObject.Parse(
                  "{\"reasoning_details\":[{\"type\":" +
                  "\"reasoning.summary\",\"summary\":\"sum\"}]}")) ==
                  "sum",
            "net1337 reasoning: plain-string/summary details read");
        check(ProviderProtocol.ExtractReasoningText(JObject.Parse(
                  "{\"reasoning_details\":\"plain\"}")) == "plain" &&
              ProviderProtocol.ExtractReasoningText(JObject.Parse(
                  "{\"reasoning_details\":[{\"type\":" +
                  "\"reasoning.encrypted\",\"data\":\"SECRET\"}]}")) ==
                  null,
            "net1337 reasoning: plain string ok, encrypted excluded (guard)");

        // G2 backlog: a secret in an endpoint PATH segment
        // (/v1/key=..., /token/<value>, /v1/sk-...) persisted in
        // plaintext settings; only query/userinfo/;matrix were cut.
        var settings = OmnixSettings.CreateDefaults();
        settings.CustomProvider.BaseUrl =
            "https://host.example/v1/key=SECRET1";
        settings.ClampLimits();
        check(settings.CustomProvider.BaseUrl ==
                  "https://host.example/v1",
            "net1337 settings: key=value path segment cut");
        settings.CustomProvider.BaseUrl =
            "https://host.example/token/SECRET2/v1";
        settings.ClampLimits();
        check(!settings.CustomProvider.BaseUrl.Contains("SECRET2"),
            "net1337 settings: credential-name path segment cut");
        settings.CustomProvider.BaseUrl =
            "https://host.example/v1/sk-liveSECRET3";
        settings.ClampLimits();
        check(!settings.CustomProvider.BaseUrl.Contains("SECRET3"),
            "net1337 settings: key-like path segment cut");
        settings.CustomProvider.BaseUrl =
            "https://host.example/TenantA/v1";
        settings.ClampLimits();
        check(settings.CustomProvider.BaseUrl ==
                  "https://host.example/TenantA/v1",
            "net1337 settings: tenant path unchanged (guard)");
        check(!ProviderProtocol.DestinationPathLabel(
                  "https://host.example/v1/token:SECRET4")
                  .Contains("SECRET4"),
            "net1337 label: colon credential segment masked");

        // G3 backlog: SSE JSON-array scanner ignored commas
        // entirely: missing/extra/leading/trailing commas were
        // accepted as a clean chunk array instead of malformed.
        var missing = Sse("[{\"a\":1} {\"b\":2}]\n");
        check(missing.Contains("[]"),
            "net1337 sse array: missing comma malformed");
        var extra = Sse("[{\"a\":1},,{\"b\":2}]\n");
        check(extra.Contains("[]"),
            "net1337 sse array: extra comma malformed");
        var trailing = Sse("[{\"a\":1},]\n");
        check(trailing.Contains("[]"),
            "net1337 sse array: trailing comma malformed");
        var clean = Sse("[{\"a\":1},{\"b\":2}]\n");
        check(clean.Count == 2 && !clean.Contains("[]"),
            "net1337 sse array: clean array unchanged (guard)");

        // G4 backlog: "event: exception" (and failure/failed)
        // frames were not error events: their data read as a
        // payload-less chunk and truncated text passed complete.
        var exc = Sse("event: exception\ndata: {\"message\":\"boom\"}\n\n");
        check(exc.Count == 1 &&
              ProviderProtocol.HasEmbeddedError(JObject.Parse(exc[0])),
            "net1337 sse: event exception is an error frame");
        var bare = Sse("event: failure\n\n");
        check(bare.Count == 1 &&
              ProviderProtocol.HasEmbeddedError(JObject.Parse(bare[0])),
            "net1337 sse: bare event failure is an error frame");
        var ping = Sse("event: ping\ndata: {\"a\":1}\n\n");
        check(ping.Count == 1 && ping[0] == "{\"a\":1}",
            "net1337 sse: ordinary event unchanged (guard)");

        // G5 backlog: ParseMode dialect synonyms fell through to
        // OpenAI shape: a Claude/Google endpoint saved as
        // "claude"/"google-gemini" got /chat/completions + Bearer.
        check(ProviderProtocol.ParseMode("claude") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("anthropic-messages") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("Anthropic Messages") ==
                  CustomApiMode.Anthropic &&
              ProviderProtocol.ParseMode("google-gemini") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("Google") ==
                  CustomApiMode.Gemini &&
              ProviderProtocol.ParseMode("gemini_ai") ==
                  CustomApiMode.Gemini,
            "net1337 ParseMode: dialect synonyms mapped");
        check(ProviderProtocol.ParseMode("openai-compatible") ==
                  CustomApiMode.OpenAi &&
              ProviderProtocol.ParseMode("anything-else") ==
                  CustomApiMode.OpenAi,
            "net1337 ParseMode: openai/unknown unchanged (guard)");

        // G6 backlog: max-tokens memory key dropped userinfo, so
        // two credential tenants on one host/path shared the
        // learned flip and poisoned each other.
        MaxTokensParamMemory.ForgetAll();
        MaxTokensParamMemory.Flip(
            "https://tenant-a:" + "pass@host.example/v1", "m1");
        check(MaxTokensParamMemory.UseCompletionTokens(
                  "https://tenant-a:" + "pass@host.example/v1", "m1") &&
              !MaxTokensParamMemory.UseCompletionTokens(
                  "https://tenant-b:" + "pass@host.example/v1", "m1") &&
              !MaxTokensParamMemory.UseCompletionTokens(
                  "https://host.example/v1", "m1"),
            "net1337 maxtokens: userinfo tenants distinct");
        MaxTokensParamMemory.ForgetAll();

        // G7 fresh: Ask synonyms (read-only/chat-only/question)
        // loosened to Plan (writes with confirmation).
        check(AgentModePolicy.Parse("read-only") == AgentMode.Ask &&
              AgentModePolicy.Parse("readonly") == AgentMode.Ask &&
              AgentModePolicy.Parse("chat only") == AgentMode.Ask &&
              AgentModePolicy.Parse("question") == AgentMode.Ask &&
              AgentModePolicy.Parse("ask only") == AgentMode.Ask &&
              AgentModePolicy.Parse("no edits") == AgentMode.Ask,
            "net1337 mode parse: Ask synonyms stay Ask");
        check(AgentModePolicy.Parse("plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("full access") == AgentMode.Edit,
            "net1337 mode parse: plan/full unchanged (guard)");

        // G8 fresh: settings merge numeric-string privacy and
        // string boolean safety values failed to parse and fell
        // back to local-wins, loosening the other host.
        var mergedPrivacy = SettingsMerge.MergeSettings(
            JObject.Parse("{\"Privacy\":2}"),
            JObject.Parse("{\"Privacy\":1}"),
            JObject.Parse("{\"Privacy\":\"0\"}"));
        check((int)mergedPrivacy["Privacy"] == 0,
            "net1337 merge: numeric-string LocalOnly wins");
        var mergedBool = SettingsMerge.MergeSettings(
            JObject.Parse("{\"ConfirmEveryWrite\":true}"),
            JObject.Parse("{\"ConfirmEveryWrite\":false}"),
            JObject.Parse("{\"ConfirmEveryWrite\":\"true\"}"));
        check(mergedBool["ConfirmEveryWrite"].Type ==
                  JTokenType.Boolean &&
              (bool)mergedBool["ConfirmEveryWrite"],
            "net1337 merge: string-true ConfirmEveryWrite wins");
        var mergedMonitor = SettingsMerge.MergeSettings(
            JObject.Parse("{\"MonitorFullChatText\":true}"),
            JObject.Parse("{\"MonitorFullChatText\":true,\"x\":1}"),
            JObject.Parse("{\"MonitorFullChatText\":\"false\"}"));
        // Remote-only change already wins by three-way rule;
        // both-changed string opt-out is the real case:
        var mergedMonitor2 = SettingsMerge.MergeSettings(
            JObject.Parse("{\"MonitorFullChatText\":false}"),
            JObject.Parse("{\"MonitorFullChatText\":true}"),
            JObject.Parse("{\"MonitorFullChatText\":\"false\"}"));
        check(mergedMonitor["MonitorFullChatText"] != null &&
              mergedMonitor2["MonitorFullChatText"].Type ==
                  JTokenType.Boolean &&
              !(bool)mergedMonitor2["MonitorFullChatText"],
            "net1337 merge: string-false monitor opt-out wins");

        // G9 fresh: choices[0].error as an ARRAY carried no
        // status/retry verdict (only the object form was read),
        // losing the 402/429 cooldown classification.
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"choices\":[{\"error\":[{\"code\":402}]}]}")) ==
                  402 &&
              ProviderProtocol.EmbeddedRetryAfterSeconds(
                  JObject.Parse(
                      "{\"choices\":[{\"error\":[{\"code\":429," +
                      "\"retry_after\":45}]}]}")) == 45,
            "net1337 embedded: choices error array status/retry");

        // G10 fresh: an absurd immediate cooldown overflowed
        // DateTime.AddSeconds and crashed the failure path.
        var health = new ProviderHealthTracker();
        bool threw = false;
        try
        {
            health.RecordFailure("prov", "model-a",
                ErrorCode.PROVIDER_ERROR, int.MaxValue);
        }
        catch { threw = true; }
        check(!threw && health.IsCircuitOpen("prov", "model-a") &&
              health.GetRemainingCooldown("prov", "model-a") <=
                  TimeSpan.FromDays(1),
            "net1337 health: huge cooldown clamped, no overflow");

        // G11 fresh: hyphen/space finish-reason spellings
        // ("content-filter", "max tokens", "tool-calls") were
        // unknown labels, not their verdicts.
        check(ProviderProtocol.NormalizeFinishReason(
                  "content-filter") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("max tokens") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("tool-calls") ==
                  ProviderProtocol.FinishToolCalls &&
              ProviderProtocol.NormalizeFinishReason("end-turn") ==
                  ProviderProtocol.FinishStop,
            "net1337 finish: separator variants are verdicts");

        // G12 fresh: Gemini bare string parts dropped the text
        // (same weak-gateway shape fixed for OpenAI content).
        var geminiBare = JObject.Parse(
            "{\"candidates\":[{\"content\":{\"parts\":" +
            "[\"hello \",{\"text\":\"world\"}]}}]}");
        check(ProviderProtocol.ParseGeminiText(geminiBare) ==
                  "hello world",
            "net1337 gemini: bare string part extracted");

        // G13 fresh: audio-transcript / inlineData chunks were
        // not payload, so post-terminal splices of them passed
        // and image/audio-only replies read as empty.
        check(ProviderProtocol.ChunkHasPayload(JObject.Parse(
                  "{\"choices\":[{\"delta\":{\"audio\":" +
                  "{\"transcript\":\"hi\"}}}]}")) &&
              ProviderProtocol.ChunkHasPayload(JObject.Parse(
                  "{\"candidates\":[{\"content\":{\"parts\":[" +
                  "{\"inlineData\":{\"mimeType\":\"image/png\"," +
                  "\"data\":\"AAAA\"}}]}}]}")),
            "net1337 chunk payload: audio/inlineData counts");
        check(!ProviderProtocol.ChunkHasPayload(JObject.Parse(
                  "{\"choices\":[{\"delta\":{}}]}")),
            "net1337 chunk payload: empty delta unchanged (guard)");
    }
}
