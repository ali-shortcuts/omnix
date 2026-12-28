using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Providers/modes/settings bug-hunt lane (2026-12-25 09:07): 08:37
// backlog (top-level JSON string array, health cap/EWMA, ambiguous
// halves re-verified) plus fresh particles.
public static class BughuntNet0907Tests
{
    private static string Source(params string[] parts)
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
            dir = dir.Parent;
        string path = dir != null ? dir.FullName : Directory.GetCurrentDirectory();
        foreach (string part in parts) path = Path.Combine(path, part);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    public static void Run(Action<bool, string> check)
    {
        // G1 backlog: top-level JSON string-array error body was
        // unscanned (root array scalars are error text, but only
        // inError scalars were collected), so a real tool/cap
        // rejection earned no resend. Nested echo arrays stay out.
        check(ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "[\"tool_choice is not supported by this model\"]"),
            "net0907 signature: top-level string-array tool rejection");
        check(ProviderProtocol.LooksLikeMaxTokensRejection(400,
                  "[[\"max_tokens is not supported; use max_completion_tokens\"]]"),
            "net0907 signature: nested top-level array cap rejection");
        check(!ProviderProtocol.LooksLikeNativeToolRejection(400,
                  "{\"data\":[\"tool_choice\"],\"note\":\"invalid temperature\"}"),
            "net0907 signature: nested echo array still unscanned (guard)");

        // G2: FastAPI/Pydantic extra_forbidden names the rejected
        // parameter only in loc; skipping loc missed the resend.
        // A loc naming a merely-missing field must not fake it.
        check(ProviderProtocol.LooksLikeNativeToolRejection(422,
                  "{\"detail\":[{\"type\":\"extra_forbidden\"," +
                  "\"loc\":[\"body\",\"tool_choice\"]," +
                  "\"msg\":\"Extra inputs are not permitted\"}]}"),
            "net0907 signature: FastAPI loc tool_choice rejection");
        check(ProviderProtocol.LooksLikeMaxTokensRejection(422,
                  "{\"detail\":[{\"type\":\"extra_forbidden\"," +
                  "\"loc\":[\"body\",\"max_tokens\"]," +
                  "\"msg\":\"Extra inputs are not permitted\"}]}"),
            "net0907 signature: FastAPI loc max_tokens rejection");
        check(!ProviderProtocol.LooksLikeNativeToolRejection(422,
                  "{\"detail\":[{\"type\":\"missing\"," +
                  "\"loc\":[\"body\",\"tool_choice\"]," +
                  "\"msg\":\"Field required\"}]}"),
            "net0907 signature: missing-field loc no fake rejection (guard)");

        // G3: error:false / error:0 is a success marker on some
        // gateways, not an embedded failure discarding the answer.
        check(!ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"error\":false,\"choices\":[{\"message\":" +
                  "{\"content\":\"hi\"}}]}")) &&
              !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"error\":0,\"choices\":[]}")) &&
              ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"error\":true,\"choices\":[]}")) &&
              ProviderProtocol.HasEmbeddedError(JObject.Parse(
                  "{\"error\":500,\"choices\":[]}")),
            "net0907 embedded error: false/0 not failure, true/500 are");

        // G4: post-terminal error trailer carrying payload bypassed
        // the post-terminal payload check and spliced a second
        // answer/tool call after finish. Payload-free cleanup
        // trailer still keeps the finished answer.
        var tracker = new ProviderStreamTracker();
        JObject chunk;
        tracker.Observe("{\"choices\":[{\"delta\":{\"content\":\"hi\"}," +
            "\"finish_reason\":\"stop\"}]}", out chunk);
        check(tracker.Observe("{\"error\":{\"code\":500},\"choices\":" +
                  "[{\"delta\":{\"content\":\"extra\"}}]}",
                  out chunk) == ProviderStreamEvent.Malformed,
            "net0907 stream: post-terminal error+payload malformed");
        var tracker2 = new ProviderStreamTracker();
        tracker2.Observe("{\"choices\":[{\"delta\":{\"content\":\"hi\"}," +
            "\"finish_reason\":\"stop\"}]}", out chunk);
        check(tracker2.Observe("{\"error\":{\"code\":500}}", out chunk) ==
                  ProviderStreamEvent.Terminal,
            "net0907 stream: post-terminal bare error trailer kept (guard)");

        // G5: Gemini catalog accepted tunedModels/ (empty id),
        // which ChatEndpoint turned into a guaranteed-404 path.
        var gemini = ProviderProtocol.ParseGeminiModels(JObject.Parse(
            "{\"models\":[{\"name\":\"tunedModels/\"}," +
            "{\"name\":\"tunedModels/abc\"},{\"name\":\"models/\"}," +
            "{\"name\":\"models/gemini-x\"}]}"));
        check(gemini.Count == 2 && gemini.Contains("tunedModels/abc") &&
              gemini.Contains("gemini-x"),
            "net0907 catalog: empty tuned-model id dropped");

        // G6 backlog (source: ProviderHealth not compiled into
        // this project): health EWMA overflow + unbounded state
        // map. A hostile/huge latency wrapped the average
        // negative; catalog-sized model floods grew _states
        // without bound.
        string health = Source("src", "OMNIX.Core", "AiGateway",
            "ProviderHealth.cs");
        check(health.Contains("MaxLatencyMs") &&
              health.Contains("Math.Min(latencyMs, MaxLatencyMs)"),
            "net0907 health: latency EWMA clamped, never wraps (source)");
        check(health.Contains("MaxStates") &&
              health.Contains("EvictOldestState"),
            "net0907 health: state cap evicts oldest (source)");

        // G7: invisible format chars loosened Ask to Plan in mode
        // parse, and hid tool-loop history from the Ask filter.
        check(AgentModePolicy.Parse("Ask\u200B") == AgentMode.Ask &&
              AgentModePolicy.Parse("\uFEFFAsk") == AgentMode.Ask &&
              AgentModePolicy.Parse("پرسش\u200F") == AgentMode.Ask &&
              AgentModePolicy.Parse("Full\u2009access") == AgentMode.Edit,
            "net0907 mode parse: invisible chars never loosen Ask");
        check(AgentModePolicy.IsToolLoopHistoryText(
                  "\uFEFFOMNIX TOOL RESULT: secret") &&
              AgentModePolicy.IsToolLoopHistoryText(
                  "\u200BOMNIX RUNTIME directive"),
            "net0907 ask history: invisible prefix still tool-loop text");

        // G8: unlinked halves where the name half carries a
        // placeholder "{}" args: it counted as complete, so the
        // routine name+{} call could execute and the real args
        // half was dropped. Ambiguous >2 stays malformed (08:37
        // backlog re-verified).
        var placeholder = new List<ProviderProtocol.ToolCallParts>
        {
            new ProviderProtocol.ToolCallParts
                { Id = "", Name = "write_to_cell", Arguments = "{}" },
            new ProviderProtocol.ToolCallParts
                { Id = "call_1", Name = "", Arguments = "{\"cell\":\"A1\"}" }
        };
        var merged = ProviderProtocol.MergeUnlinkedToolHalves(placeholder);
        check(merged.Count == 1 && merged[0].Name == "write_to_cell" &&
              merged[0].Arguments == "{\"cell\":\"A1\"}",
            "net0907 stream: placeholder-args name half merges real args");
        var ambiguous = new List<ProviderProtocol.ToolCallParts>
        {
            new ProviderProtocol.ToolCallParts
                { Id = "", Name = "write_to_cell", Arguments = "{}" },
            new ProviderProtocol.ToolCallParts
                { Id = "", Name = "read_range", Arguments = "" },
            new ProviderProtocol.ToolCallParts
                { Id = "call_1", Name = "", Arguments = "{\"cell\":\"A1\"}" }
        };
        check(ProviderProtocol.MergeUnlinkedToolHalves(ambiguous).Count == 3,
            "net0907 stream: ambiguous >2 halves malformed by design (guard)");

        // G9: destination label percent-encoding hid =/; from the
        // masking, showing session/token values in consent prompts.
        string label = ProviderProtocol.DestinationPathLabel(
            "https://example.com/token%3DSECRET1/v1");
        check(!label.Contains("SECRET1") && label.Contains("/v1"),
            "net0907 destination label: percent-encoded token= masked");
        string label2 = ProviderProtocol.DestinationPathLabel(
            "https://example.com/v1%3Bsid%3DSECRET1/tenant");
        check(!label2.Contains("SECRET1"),
            "net0907 destination label: percent-encoded ;sid= masked");

        // G11: settings-change lines echoed the CURRENT provider/
        // model raw; a key pasted into those fields leaked to the
        // provider even though read_omnix_settings redacts them.
        string keyLike = "sk-" + "proj-abcdefghijklmnopqrstuvwxyz0123456789ABCD";
        var settings = OmnixSettings.CreateDefaults();
        settings.SelectedProviderId = "groq";
        settings.Models["groq"] = keyLike;
        string error;
        var change = ModelSelfAccess.Parse(
            "{\"changes\":{\"model\":\"llama-x\"}}",
            settings, "Excel", out error);
        check(change != null &&
              !string.Join("\n", change.LinesEn.ToArray()).Contains(keyLike) &&
              !string.Join("\n", change.LinesFa.ToArray()).Contains(keyLike),
            "net0907 settings parse: key-like current model redacted in lines");

        // G10 (source): message-shaped tool_calls beside delta text
        // in the final chunk were gated out by the delta-text
        // check, so the call never executed.
        string client = Source("src", "OMNIX.Core", "AiGateway", "Http",
            "OpenAiCompatibleClient.cs");
        check(!client.Contains(
                  "if (string.IsNullOrEmpty(delta) &&\n                                            orderedAccumulators.Count == 0)"),
            "net0907 stream: message tool calls not gated on delta text (source)");

        // G12: hide capabilities auto-applied in Full access,
        // unlike worksheet.visibility/range.hide_rows.
        check(AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                  ToolNames.ExecuteOfficeCapability,
                  "{\"capability\":\"slide.hidden\",\"args\":{\"slide\":1,\"hidden\":true}}") &&
              AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                  ToolNames.ExecuteOfficeCapability,
                  "{\"capability\":\"shape.visible\",\"args\":{\"visible\":false}}") &&
              AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                  ToolNames.ExecuteOfficeCapability,
                  "{\"capability\":\"name.visible\",\"args\":{\"visible\":false}}") &&
              AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                  ToolNames.ExecuteOfficeCapability,
                  "{\"capability\":\"note.visible\",\"args\":{\"visible\":false}}"),
            "net0907 high-risk: hide capabilities confirm in Full access");

        // G13 (source): failures recorded while the circuit is
        // already open (stale/in-flight; sends are blocked) must
        // not escalate/extend the cooldown.
        check(health.Contains("CircuitOpenUntilUtc.Value > DateTime.UtcNow") &&
              health.Contains("already open"),
            "net0907 health: open circuit not escalated by stale failures (source)");

        // G14: a huge per-model test timeout threw inside
        // CancellationTokenSource and failed every probe unrun.
        check(ModelTestPipeline.TimeoutFor("m", "m",
                  TimeSpan.FromDays(365)) <= TimeSpan.FromMinutes(5) &&
              ModelTestPipeline.TimeoutFor("m", "m",
                  TimeSpan.FromSeconds(60)) == TimeSpan.FromSeconds(60),
            "net0907 model test: huge timeout clamped, sane kept");

        // G15: a case-variant catalog id was promoted as the
        // known-free model; ids are case-sensitive, a stale free
        // id must fail visibly, not match a different model.
        var ordered = ProviderPresets.OrderModels(
            ProviderPresets.Get("zai"),
            new[] { "paid-a", "GLM-4.7-FLASH" });
        check(ordered.Count == 2 && ordered[0] == "paid-a",
            "net0907 catalog: case-variant not promoted as known-free");
    }
}
