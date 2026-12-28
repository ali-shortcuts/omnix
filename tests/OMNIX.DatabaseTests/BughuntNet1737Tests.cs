using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Tools;

// Provider/agent/modes bug-hunt lane (2026-12-23 17:37): pause_turn and
// Gemini finish reasons, empty finish_reason shadowing, EOF overwriting a
// known truncation, 504/524 resend policy, Retry-After exponent form,
// embedded content-policy category, scalar tool arguments, SSE empty
// data:/event: spacing. Mocked shapes only; no live provider.
public static class BughuntNet1737Tests
{
    private static List<string> ReadSse(string text)
    {
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(text)))
            return SseLineReader.ReadDataLines(ms, CancellationToken.None).ToList();
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }

    private static string Source(params string[] parts)
    {
        string path = RepoRoot();
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    public static void Run(Action<bool, string> check)
    {
        // ---- Finish reasons: pause_turn is not a completed answer ----
        check(ProviderProtocol.NormalizeFinishReason("pause_turn") ==
                  ProviderProtocol.FinishPauseTurn &&
              ProviderProtocol.NormalizeFinishReason("end_turn") ==
                  ProviderProtocol.FinishStop,
            "net1737: Anthropic pause_turn stays incomplete, never stop");

        // ---- Gemini block/tool-failure finish reasons ----
        check(ProviderProtocol.NormalizeFinishReason("LANGUAGE") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("IMAGE_PROHIBITED_CONTENT") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("IMAGE_OTHER") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("NO_IMAGE") ==
                  ProviderProtocol.FinishContentFilter,
            "net1737: Gemini language/image blocks are content_filter");
        check(ProviderProtocol.NormalizeFinishReason("MALFORMED_FUNCTION_CALL") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("UNEXPECTED_TOOL_CALL") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("TOO_MANY_TOOL_CALLS") ==
                  ProviderProtocol.FinishError,
            "net1737: Gemini tool-call failures are finish error");

        // ---- Empty finish_reason must not shadow the real one ----
        var shadowed = JObject.Parse(
            "{\"choices\":[{\"finish_reason\":\"\",\"delta\":" +
            "{\"finish_reason\":\"stop\"}}]}");
        check(ProviderProtocol.ExtractFinishReason(shadowed) ==
                  ProviderProtocol.FinishStop,
            "net1737: blank finish_reason does not shadow delta value");
        var tracker = new ProviderStreamTracker();
        JObject chunk;
        tracker.Observe(
            "{\"choices\":[{\"finish_reason\":\" \",\"delta\":" +
            "{\"content\":\"hi\",\"finish_reason\":\"stop\"}}]}", out chunk);
        check(tracker.IsComplete,
            "net1737: blank finish_reason chunk still terminal via delta");
        var catalog = ProviderProtocol.ParseDataModels(JObject.Parse(
            "{\"data\":[{\"id\":\" \",\"name\":\"model-a\"}]}"));
        check(catalog.Count == 1 && catalog[0] == "model-a",
            "net1737: blank catalog id falls back to name");

        // ---- EOF acceptance keeps a known truncation ----
        var anthropic = new ProviderStreamTracker();
        anthropic.Observe(
            "{\"type\":\"content_block_delta\",\"delta\":" +
            "{\"type\":\"text_delta\",\"text\":\"partial\"}}", out chunk);
        anthropic.Observe(
            "{\"type\":\"message_delta\",\"delta\":" +
            "{\"stop_reason\":\"max_tokens\"}}", out chunk);
        // Provenance (NET3): net0337/net1007 (later) made the
        // message_delta stop_reason the terminal verdict, so
        // the truncation is known AND complete before any
        // message_stop; EOF must not relabel it (next check).
        check(anthropic.IsComplete &&
              anthropic.FinishReason == ProviderProtocol.FinishLength,
            "net1737: message_delta max_tokens known before message_stop");
        string client = Source("src", "OMNIX.Core", "AiGateway", "Http",
            "OpenAiCompatibleClient.cs");
        check(client.Contains("finishReason == ProviderProtocol.FinishStop") &&
              client.Contains("FinishEofUnverified"),
            "net1737: EOF acceptance only relabels absent/stop finish");

        // ---- 504/524: upstream may still be processing; never resend ----
        // HttpStatusMapper/RetryPolicy are outside the pure-test slice;
        // pin the mapping at source level (Timeout => IsRetryable false).
        string contracts = Source("src", "OMNIX.Core", "AiGateway",
            "ProviderContracts.cs");
        check(contracts.Contains("case 504:") &&
              contracts.Contains("case 524:") &&
              contracts.IndexOf("case 504:", StringComparison.Ordinal) <
              contracts.IndexOf("provider_timeout", StringComparison.Ordinal) &&
              ProviderProtocol.CategoryForHttpStatus(503) ==
                  "provider_unavailable",
            "net1737: 504/524 map to provider_timeout, 503 stays unavailable");

        // ---- Retry-After exponent form in error body ----
        check(ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"retry_after\":1e2}") == 100 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"retry_after\":2.5e1}") == 25 &&
              ProviderProtocol.BodyRetryAfterSeconds(
                  "{\"retry_after\":5}") == 5,
            "net1737: body retry_after exponent form parsed whole");

        // ---- Embedded content-policy error is a request rejection ----
        check(ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"code\":\"content_policy_violation\"}}")) == 400 &&
              ProviderProtocol.EmbeddedErrorStatus(JObject.Parse(
                  "{\"error\":{\"type\":\"moderation_blocked\"}}")) == 400,
            "net1737: embedded content-policy maps to 400, no circuit");

        // ---- Scalar tool arguments are malformed, never "{}" ----
        check(client.Contains("__MALFORMED_NATIVE_TOOL_ARGUMENTS__") &&
              client.Contains("ArgumentText(") &&
              !client.Contains("ToolArgumentsJson(\n                        call.SelectToken"),
            "net1737: scalar native arguments route to malformed sentinel");

        // ---- SSE: empty data: line inside a multi-line event ----
        var emptyMid = ReadSse(
            "data: {\"a\":\ndata:\ndata: 1}\n\ndata: [DONE]\n\n");
        check(emptyMid.Count == 2 &&
              emptyMid[0].Replace("\n", "").Replace(" ", "") == "{\"a\":1}",
            "net1737: empty data line does not flush half-written JSON");
        // ---- Mode snapshot: mid-request switch can only tighten ----
        check(AgentModePolicy.MoreRestrictive(AgentMode.Ask, AgentMode.Edit) ==
                  AgentMode.Ask &&
              AgentModePolicy.MoreRestrictive(AgentMode.Plan, AgentMode.Edit) ==
                  AgentMode.Plan &&
              AgentModePolicy.MoreRestrictive(AgentMode.Edit, AgentMode.Ask) ==
                  AgentMode.Ask &&
              AgentModePolicy.MoreRestrictive(AgentMode.Edit, AgentMode.Edit) ==
                  AgentMode.Edit,
            "net1737: effective mode is the more restrictive of start/live");
        string executor = Source("src", "OMNIX.Core", "Tools",
            "ToolExecutor.cs");
        string gateway = Source("src", "OMNIX.Core", "AiGateway",
            "AiGateway.cs");
        check(executor.Contains("EffectiveMode()") &&
              executor.Contains("IsToolBlocked(EffectiveMode(), call.Name)") &&
              gateway.Contains("toolExecutor.RequestMode = agentMode") &&
              gateway.Contains("call == null && !askMode && !accessClarified"),
            "net1737: request mode pinned, pre-apply re-check, Ask repair off");

        // ---- Full-access high-risk siblings confirm ----
        check(AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                  ToolNames.ExecuteOfficeCapability,
                  "{\"capability\":\"header.even_page\"}") &&
              AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                  ToolNames.ExecuteOfficeCapability,
                  "{\"capability\":\"transition.apply_all\"}") &&
              AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                  ToolNames.ExecuteOfficeCapability,
                  "{\"capability\":\"notes.set\"}") &&
              AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                  ToolNames.ExecuteOfficeCapability,
                  "{\"capability\":\"page.header_footer_sides\"}"),
            "net1737: document-wide capability siblings confirm in Full");

        // ---- SSE: spaced event: field recognized, same-event ----
        // Spec (net0837/net0937): an event: line between data: lines
        // belongs to the SAME event; only blank/completeness
        // dispatches. Spacing tolerance must still recognize it.
        var spaced = ReadSse(
            "data: {\"a\":\nevent : message\ndata: 1}\n\n" +
            "data: [DONE]\n");
        check(spaced.Count == 2 &&
              spaced[0].Replace("\n", "") == "{\"a\":1}" &&
              spaced[1] == "[DONE]",
            "net1737: spaced event field recognized, no half dispatch");
        var spacedFirst = ReadSse(
            "event : message\ndata: {\"b\":2}\n\n");
        check(spacedFirst.Count == 1 && spacedFirst[0] == "{\"b\":2}",
            "net1737: spaced event field separates pending event");
    }
}
