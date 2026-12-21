using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Overnight provider hardening: per-tool schemas, finish-reason handling,
// per-model health policy inputs (402/429 cooldowns, failover usefulness),
// strict-terminal-marker EOF policy, SuggestFailover offer policy and the
// keyless Kilo first-run default. Pure components only; WPF dialog and
// gateway loop wiring are covered by contract gates + real-Office proof.
public static class NightProviderTests
{
    public static void Run(Action<bool, string> check)
    {
        // ---- Per-tool schemas: catalog == hard whitelist, both dialects ----
        var whitelist = new HashSet<string>(ToolNames.AllWhitelisted);
        check(whitelist.SetEquals(ToolSchemas.Names),
            "night provider: tool schema catalog equals hard whitelist");
        check(ToolSchemas.Names.Count == ToolSchemas.Names.Distinct().Count(),
            "night provider: tool schema names are unique");

        var openAi = ToolSchemas.BuildOpenAiTools();
        check(openAi.Count == whitelist.Count,
            "night provider: one OpenAI function per whitelisted tool");
        var openAiNames = openAi.OfType<JObject>()
            .Select(t => (string)t.SelectToken("function.name")).ToList();
        check(whitelist.SetEquals(openAiNames) && !openAiNames.Contains("omnix_tool"),
            "night provider: OpenAI tools are per-tool, no wrapper");
        check(openAi.OfType<JObject>().All(t =>
                (string)t["type"] == "function" &&
                (string)t.SelectToken("function.parameters.type") == "object" &&
                t.SelectToken("function.parameters.properties") is JObject &&
                (bool)t.SelectToken("function.parameters.additionalProperties")),
            "night provider: OpenAI schemas are permissive objects");

        var writeCell = openAi.OfType<JObject>().First(t =>
            (string)t.SelectToken("function.name") == "write_to_cell");
        var required = writeCell.SelectToken("function.parameters.required")
            .Values<string>().ToList();
        check(required.Contains("sheet") && required.Contains("address") &&
              required.Contains("value"),
            "night provider: write_to_cell required args");
        check(writeCell.SelectToken("function.parameters.properties.value.type") == null,
            "night provider: write_to_cell value keeps any JSON type");
        var table = openAi.OfType<JObject>().First(t =>
            (string)t.SelectToken("function.name") == "create_data_table");
        check((string)table.SelectToken(
                "function.parameters.properties.headers.items.type") == "string" &&
              (string)table.SelectToken(
                "function.parameters.properties.rows.items.type") == "array",
            "night provider: create_data_table typed arrays");
        var format = openAi.OfType<JObject>().First(t =>
            (string)t.SelectToken("function.name") == "format_range");
        check(format.SelectToken(
                "function.parameters.properties.horizontalAlignment.enum")
                .Values<string>().Contains("center"),
            "night provider: format_range alignment enum");
        var noArgs = openAi.OfType<JObject>().First(t =>
            (string)t.SelectToken("function.name") == "read_office_access");
        check(noArgs.SelectToken("function.parameters.required") == null &&
              ((JObject)noArgs.SelectToken("function.parameters.properties")).Count == 0,
            "night provider: no-arg tool has empty schema");

        var anthropic = ToolSchemas.BuildAnthropicTools();
        check(anthropic.Count == whitelist.Count &&
              anthropic.OfType<JObject>().All(t =>
                  t["input_schema"] is JObject && t["function"] == null),
            "night provider: Anthropic tools use input_schema per tool");

        // Payload size stays bounded (sent every provider round).
        int schemaChars = openAi.ToString(Newtonsoft.Json.Formatting.None).Length;
        check(schemaChars < 24000,
            "night provider: per-tool schema payload bounded (" + schemaChars + " chars)");

        // ---- Finish reasons: normalization across dialects ----
        check(ProviderProtocol.NormalizeFinishReason("stop") == "stop" &&
              ProviderProtocol.NormalizeFinishReason("end_turn") == "stop" &&
              ProviderProtocol.NormalizeFinishReason("tool_calls") == "tool_calls" &&
              ProviderProtocol.NormalizeFinishReason("tool_use") == "tool_calls" &&
              ProviderProtocol.NormalizeFinishReason("length") == "length" &&
              ProviderProtocol.NormalizeFinishReason("MAX_TOKENS") == "length" &&
              ProviderProtocol.NormalizeFinishReason("content_filter") == "content_filter" &&
              ProviderProtocol.NormalizeFinishReason("SAFETY") == "content_filter" &&
              ProviderProtocol.NormalizeFinishReason("refusal") == "content_filter" &&
              ProviderProtocol.NormalizeFinishReason("error") == "error" &&
              ProviderProtocol.NormalizeFinishReason(null) == null &&
              ProviderProtocol.NormalizeFinishReason("  ") == null,
            "night provider: finish reasons normalize across dialects");
        check(ProviderProtocol.NormalizeFinishReason("Some New Reason!") == "somenewreason",
            "night provider: unknown finish reason stays visible, label-safe");

        check(ProviderProtocol.ExtractFinishReason(JObject.Parse(
                "{\"choices\":[{\"finish_reason\":\"length\"}]}")) == "length" &&
              ProviderProtocol.ExtractFinishReason(JObject.Parse(
                "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"max_tokens\"}}")) == "length" &&
              ProviderProtocol.ExtractFinishReason(JObject.Parse(
                "{\"candidates\":[{\"finishReason\":\"MAX_TOKENS\"}]}")) == "length" &&
              ProviderProtocol.ExtractFinishReason(JObject.Parse(
                "{\"done\":true,\"done_reason\":\"length\"}")) == "length" &&
              ProviderProtocol.ExtractFinishReason(JObject.Parse(
                "{\"choices\":[{\"delta\":{\"content\":\"hi\"}}]}")) == null,
            "night provider: finish reason extracted from every dialect shape");

        // Tracker captures Anthropic stop_reason before message_stop, and
        // OpenAI length as terminal-but-truncated (not clean success).
        var anthropicStream = new ProviderStreamTracker();
        JObject chunk;
        anthropicStream.Observe(
            "{\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"max_tokens\"}}", out chunk);
        check(anthropicStream.FinishReason == "length" && !anthropicStream.IsComplete,
            "night provider: tracker captures stop_reason before message_stop");
        anthropicStream.Observe("{\"type\":\"message_stop\"}", out chunk);
        check(anthropicStream.IsComplete && anthropicStream.FinishReason == "length",
            "night provider: tracker keeps finish reason at terminal");
        var lengthStream = new ProviderStreamTracker();
        check(lengthStream.Observe(
                "{\"choices\":[{\"delta\":{\"content\":\"partial\"},\"finish_reason\":\"length\"}]}",
                out chunk) == ProviderStreamEvent.Terminal &&
              lengthStream.FinishReason == "length",
            "night provider: length finish is terminal with reason retained");

        // ---- Strict terminal marker: EOF policy ----
        check(ProviderProtocol.ShouldAcceptEofWithoutTerminal("A complete answer.", false),
            "night provider: clean EOF plain text accepted as eof_unverified");
        check(!ProviderProtocol.ShouldAcceptEofWithoutTerminal("A complete answer.", true),
            "night provider: EOF with native tool calls stays strict");
        check(!ProviderProtocol.ShouldAcceptEofWithoutTerminal("", false) &&
              !ProviderProtocol.ShouldAcceptEofWithoutTerminal("   ", false) &&
              !ProviderProtocol.ShouldAcceptEofWithoutTerminal(null, false),
            "night provider: EOF with no text stays an error");
        check(!ProviderProtocol.ShouldAcceptEofWithoutTerminal(
                "```omnix_tool\n{\"tool\":\"write_to_cell\"", false) &&
              !ProviderProtocol.ShouldAcceptEofWithoutTerminal(
                "<tool_call>omnix_tool {}", false),
            "night provider: EOF with tool-protocol text stays strict");

        // ---- 402 / 429 immediate per-model cooldown policy ----
        check(ProviderProtocol.ImmediateCooldownSeconds(
                "Provider=Mistral; HTTP=402; category=payment_required; provider_response_body=REDACTED") == 300,
            "night provider: 402 opens immediate cooldown");
        check(ProviderProtocol.ImmediateCooldownSeconds(
                "Provider=OpenRouter; HTTP=429; category=rate_limit_or_quota; retry_after_seconds=86400") == 3600,
            "night provider: daily-quota 429 cooldown capped at one hour");
        check(ProviderProtocol.ImmediateCooldownSeconds(
                "Provider=Groq; HTTP=429; category=rate_limit_or_quota; retry_after_seconds=120") == 120,
            "night provider: long Retry-After 429 cooldown honored");
        check(ProviderProtocol.ImmediateCooldownSeconds(
                "Provider=Groq; HTTP=429; category=rate_limit_or_quota; retry_after_seconds=5") == 0,
            "night provider: short-refill 429 earns retry, not circuit");
        check(ProviderProtocol.ImmediateCooldownSeconds(
                "Provider=Groq; HTTP=429; category=rate_limit_or_quota") == 0,
            "night provider: 429 without Retry-After uses failure threshold");
        check(ProviderProtocol.ImmediateCooldownSeconds(
                "Provider=X; HTTP=503; category=provider_unavailable") == 0 &&
              ProviderProtocol.ImmediateCooldownSeconds(null) == 0,
            "night provider: other failures use failure threshold");

        // ---- Failover usefulness: deterministic request errors excluded ----
        check(!ProviderProtocol.FailoverCanHelp(
                "Provider=X; HTTP=422; category=request_rejected") &&
              !ProviderProtocol.FailoverCanHelp(
                "Provider=X; HTTP=413; category=request_too_large") &&
              !ProviderProtocol.FailoverCanHelp(
                "Provider=X; HTTP=409; category=provider_conflict"),
            "night provider: deterministic request errors do not suggest failover");
        check(ProviderProtocol.FailoverCanHelp(
                "Provider=X; HTTP=402; category=payment_required") &&
              ProviderProtocol.FailoverCanHelp(
                "Provider=X; HTTP=429; category=rate_limit_or_quota") &&
              ProviderProtocol.FailoverCanHelp(
                "Provider=X; HTTP=503; category=provider_unavailable") &&
              ProviderProtocol.FailoverCanHelp("no category here"),
            "night provider: quota/outage failures suggest failover");
        check(ProviderProtocol.ProviderCategory(
                "Provider=X; category=Rate_Limit_Or_Quota; retry_after_seconds=9") ==
                "rate_limit_or_quota" &&
              ProviderProtocol.RetryAfterSecondsFromDetails(
                "category=rate_limit_or_quota; retry_after_seconds=9") == 9 &&
              ProviderProtocol.RetryAfterSecondsFromDetails("category=x") == -1,
            "night provider: category/retry-after parsing from redacted details");

        // ---- SuggestFailover offer policy ----
        check(FailoverPolicy.Decide("kilo", "groq", false, false) ==
                FailoverOffer.SwitchAndRetry,
            "night provider: failover switch+retry when nothing written");
        check(FailoverPolicy.Decide("kilo", "groq", true, false) ==
                FailoverOffer.SwitchOnly,
            "night provider: failover switch-only after applied writes");
        check(FailoverPolicy.Decide("kilo", "kilo", false, false) ==
                FailoverOffer.None &&
              FailoverPolicy.Decide("kilo", "", false, false) ==
                FailoverOffer.None &&
              FailoverPolicy.Decide("kilo", null, false, false) ==
                FailoverOffer.None &&
              FailoverPolicy.Decide("kilo", "groq", false, true) ==
                FailoverOffer.None,
            "night provider: no failover offer for same/empty/cancelled");

        // ---- First-run keyless Kilo default correctness ----
        var defaults = OmnixSettings.CreateDefaults();
        check(defaults.SelectedProviderId == "kilo",
            "night provider: first-run default provider is keyless Kilo");
        string kiloModel;
        check(defaults.Models.TryGetValue("kilo", out kiloModel) &&
              kiloModel == "kilo-auto/free",
            "night provider: first-run Kilo model is the free router");
        var preset = ProviderPresets.Get(defaults.SelectedProviderId);
        check(preset != null && !preset.RequiresApiKey &&
              preset.DefaultModel == kiloModel,
            "night provider: default provider needs no key and matches preset");
    }
}
