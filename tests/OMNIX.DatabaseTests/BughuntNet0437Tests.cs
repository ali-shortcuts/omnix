using System;
using System.IO;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Provider/agent/settings particle hunt (net0437, 2026-12-24 04:37):
// case-distinct SavedModels merge, huge-integer settings merge crash,
// literal "null" finish_reason, post-terminal refusal/initial-text
// payload, empty tool_calls shadowing legacy function_call.
// Mocked shapes only; no live provider, no real keys.
public static class BughuntNet0437Tests
{
    private static string RepoRoot()
    {
        string cwd = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && cwd != null; i++)
        {
            if (File.Exists(Path.Combine(cwd, "src", "OMNIX.Core",
                    "AiGateway", "AiGateway.cs")))
                return cwd;
            cwd = Path.GetDirectoryName(cwd);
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
        // 1. SavedModels set merge is case-sensitive: "Qwen/X" and
        // "qwen/x" are different models; both kept must survive, and
        // removing one must not remove the other.
        var merged = SettingsMerge.MergeSettings(
            JObject.Parse("{\"SavedModels\":{\"p\":[\"Qwen/X\"]}}"),
            JObject.Parse("{\"SavedModels\":{\"p\":[\"Qwen/X\",\"qwen/x\"]}}"),
            JObject.Parse("{\"SavedModels\":{\"p\":[\"Qwen/X\",\"Other/Y\"]}}"));
        var kept = (JArray)merged["SavedModels"]["p"];
        check(kept.Count == 3,
            "net0437: case-distinct saved models both survive set merge");
        var merged2 = SettingsMerge.MergeSettings(
            JObject.Parse("{\"SavedModels\":{\"p\":[\"Qwen/X\",\"qwen/x\"]}}"),
            JObject.Parse("{\"SavedModels\":{\"p\":[\"qwen/x\"]}}"),
            JObject.Parse("{\"SavedModels\":{\"p\":[\"Qwen/X\",\"qwen/x\",\"New/Z\"]}}"));
        var kept2 = (JArray)merged2["SavedModels"]["p"];
        check(kept2.Count == 2 &&
              kept2.ToString().IndexOf("qwen/x", StringComparison.Ordinal) >= 0 &&
              kept2.ToString().IndexOf("Qwen/X", StringComparison.Ordinal) < 0,
            "net0437: removing one case variant keeps the other");

        // 2. Huge integers in a hand-edited settings file must not
        // crash the merge (Value<int> overflow).
        bool threw = false;
        JObject huge = null;
        try
        {
            huge = SettingsMerge.MergeSettings(
                JObject.Parse("{\"ContextMaxChars\":1000}"),
                JObject.Parse("{\"ContextMaxChars\":99999999999999999999}"),
                JObject.Parse("{\"ContextMaxChars\":2000}"));
        }
        catch { threw = true; }
        check(!threw && huge != null,
            "net0437: huge integer settings value does not crash merge");

        // 3. Literal "null"/"none" finish_reason is absence.
        check(ProviderProtocol.NormalizeFinishReason("null") == null &&
              ProviderProtocol.NormalizeFinishReason("None") == null &&
              ProviderProtocol.NormalizeFinishReason("undefined") == null,
            "net0437: literal null/none finish reason is absent");
        check(ProviderProtocol.ExtractFinishReason(JObject.Parse(
                  "{\"choices\":[{\"finish_reason\":\"null\",\"delta\":{\"finish_reason\":\"length\"}}]}"))
              == ProviderProtocol.FinishLength,
            "net0437: null finish_reason does not shadow nested real one");
        check(ProviderProtocol.ExtractFinishReason(JObject.Parse(
                  "{\"choices\":[{\"finish_reason\":\"!!!\",\"delta\":{\"finish_reason\":\"stop\"}}]}"))
              == ProviderProtocol.FinishStop,
            "net0437: garbage finish_reason does not shadow nested real one");

        // Stream: chunk with finish_reason "null" is not terminal;
        // the following real chunk is not a post-terminal violation.
        var tracker = new ProviderStreamTracker();
        JObject chunk;
        var e1 = tracker.Observe(
            "{\"choices\":[{\"delta\":{\"content\":\"hi\"},\"finish_reason\":\"null\"}]}",
            out chunk);
        var e2 = tracker.Observe(
            "{\"choices\":[{\"delta\":{\"content\":\" there\"},\"finish_reason\":\"stop\"}]}",
            out chunk);
        check(e1 == ProviderStreamEvent.Chunk &&
              e2 == ProviderStreamEvent.Terminal && tracker.IsComplete &&
              tracker.FinishReason == ProviderProtocol.FinishStop,
            "net0437: null finish_reason chunk does not end stream early");

        // 4. Post-terminal refusal / Anthropic initial text is payload.
        var t2 = new ProviderStreamTracker();
        t2.Observe("{\"choices\":[{\"delta\":{\"content\":\"a\"},\"finish_reason\":\"stop\"}]}",
            out chunk);
        var afterRefusal = t2.Observe(
            "{\"choices\":[{\"delta\":{\"refusal\":\"no\"}}]}", out chunk);
        check(afterRefusal == ProviderStreamEvent.Malformed,
            "net0437: post-terminal refusal delta is payload, not trailer");
        var t3 = new ProviderStreamTracker();
        t3.Observe("{\"type\":\"message_stop\"}", out chunk);
        var afterText = t3.Observe(
            "{\"type\":\"content_block_start\",\"content_block\":{\"type\":\"text\",\"text\":\"late\"}}",
            out chunk);
        check(afterText == ProviderStreamEvent.Malformed,
            "net0437: post-terminal content_block initial text is payload");
        // Metadata trailer still accepted.
        var t4 = new ProviderStreamTracker();
        t4.Observe("{\"choices\":[{\"delta\":{\"content\":\"a\"},\"finish_reason\":\"stop\"}]}",
            out chunk);
        var trailer = t4.Observe(
            "{\"choices\":[],\"usage\":{\"total_tokens\":3}}", out chunk);
        check(trailer != ProviderStreamEvent.Malformed,
            "net0437: usage trailer after finish still accepted");

        // 5. Empty tool_calls must not shadow legacy function_call
        // (whole-body + streaming paths; source-wired).
        string client = Source("src", "OMNIX.Core", "AiGateway", "Http",
            "OpenAiCompatibleClient.cs");
        int guards = 0, at = 0;
        while ((at = client.IndexOf("OfType<JObject>().Any()",
                   at, StringComparison.Ordinal)) >= 0)
        { guards++; at += 10; }
        check(guards >= 2,
            "net0437: empty tool_calls legacy fallback wired both paths");

        // 6. Applied-but-failed write: identical retry warn-blocks
        // (no transient-failure replay), repeat after warning trips
        // instead of Recover (writes did land).
        var breaker = new DuplicateCallBreaker();
        check(breaker.Check("insert_slide", "{\"title\":\"A\"}", true) ==
              DuplicateCallDecision.Allow,
            "net0437: first write allowed");
        breaker.NoteOutcome("insert_slide", "{\"title\":\"A\"}", true,
            ToolCallOutcome.ExecutedAppliedFailure);
        check(breaker.Check("insert_slide", "{\"title\":\"A\"}", true) ==
              DuplicateCallDecision.WarnBlock,
            "net0437: applied-failure identical retry warn-blocked");
        check(breaker.Check("insert_slide", "{\"title\":\"A\"}", true) ==
              DuplicateCallDecision.Trip,
            "net0437: repeat after applied-failure warning trips, no recover");
        string gateway = Source("src", "OMNIX.Core", "AiGateway",
            "AiGateway.cs");
        check(gateway.IndexOf("ExecutedAppliedFailure",
                  StringComparison.Ordinal) >= 0,
            "net0437: gateway reports applied-failure outcome");

        // 7. Pending provider/model dropped after newer manual choice.
        var settings = new OmnixSettings
        {
            SelectedProviderId = "openrouter",
            Models = new Dictionary<string, string>
                { { "openrouter", "modelY" } },
            PendingProviderId = "groq",
            PendingModel = "modelX",
            PendingProviderFrom = "gemini",
            PendingModelFrom = "modelOld"
        };
        ModelSelfAccess.ApplyPending(settings);
        check(settings.SelectedProviderId == "openrouter" &&
              settings.Models["openrouter"] == "modelY" &&
              settings.PendingProviderId == null,
            "net0437: stale pending provider does not override manual choice");
        var settings2 = new OmnixSettings
        {
            SelectedProviderId = "gemini",
            Models = new Dictionary<string, string>
                { { "gemini", "modelOld" } },
            PendingProviderId = "groq",
            PendingModel = "modelX",
            PendingProviderFrom = "gemini",
            PendingModelFrom = "modelOld"
        };
        ModelSelfAccess.ApplyPending(settings2);
        check(settings2.SelectedProviderId == "groq" &&
              settings2.Models["groq"] == "modelX",
            "net0437: fresh pending provider still applies");

        // 8/9. Database confirmation mode capture + spec budget
        // charging every failure shape (source-wired; ToolExecutor
        // is not compiled into this test assembly).
        string executor = Source("src", "OMNIX.Core", "Tools",
            "ToolExecutor.cs");
        int dbAt = executor.IndexOf(
            "private async Task<ToolResult> ExecuteDatabaseAsync",
            StringComparison.Ordinal);
        string dbBody = dbAt >= 0 ? executor.Substring(dbAt) : "";
        // EffectiveMode = request-pinned mode tightened by live mode
        // (stricter than the live-only CurrentAgentMode capture).
        int captureAt = dbBody.IndexOf(
            "AgentMode modeBeforeDbConfirmation = EffectiveMode();",
            StringComparison.Ordinal);
        int confirmAt = dbBody.IndexOf(
            "await WriteConfirmation(preview, ct)",
            StringComparison.Ordinal);
        check(captureAt >= 0 && confirmAt > captureAt &&
              dbBody.IndexOf("ModeTightenedAfterConfirmation(modeBeforeDbConfirmation)",
                  StringComparison.Ordinal) > confirmAt &&
              dbBody.IndexOf("confirmedMode = modeBeforeDbConfirmation",
                  StringComparison.Ordinal) > confirmAt,
            "net0437: database mode captured before confirmation, rechecked after");
        int charged = 0, pos = 0;
        while ((pos = dbBody.IndexOf("SpecFailureCharged(call,",
                   pos, StringComparison.Ordinal)) >= 0)
        { charged++; pos += 10; }
        check(charged >= 7,
            "net0437: all database spec failure shapes charge budget");

        // 10. Unmapped truncated/interrupted finish reasons must
        // not read as unknown success (partial tool call executes).
        check(ProviderProtocol.NormalizeFinishReason("model_length") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason("incomplete") ==
                  ProviderProtocol.FinishLength &&
              ProviderProtocol.NormalizeFinishReason(
                  "insufficient_system_resource") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("interrupted") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason(
                  "FINISH_REASON_UNSPECIFIED") == null &&
              ProviderProtocol.NormalizeFinishReason("eos_token") ==
                  ProviderProtocol.FinishStop,
            "net0437: truncated/interrupted finish reasons mapped safely");
        // image_other/no_image: content_filter on the v0.2 tree
        // (empty blocked reply must not open the circuit).
        check(ProviderProtocol.NormalizeFinishReason("image_other") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason("no_image") ==
                  ProviderProtocol.FinishContentFilter &&
              ProviderProtocol.NormalizeFinishReason(
                  "missing_thought_signature") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("malformed_response") ==
                  ProviderProtocol.FinishError &&
              ProviderProtocol.NormalizeFinishReason("tool_call") ==
                  ProviderProtocol.FinishToolCalls,
            "net0437: gemini failed finish reasons mapped to error");

        // 11. Queued snapshot + remote reload: flush must not revert
        // the other host's changes or resurrect its rotated-out key.
        {
            string dir = Path.Combine(Path.GetTempPath(),
                "omnix-net0437-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "settings.dat");
            using (var excel = new SettingsManager(path, false,
                       new FakeProtector()))
            {
                excel.Settings.UiLanguage = "en";
                excel.SetApiKey("groq", "sk-old-key");
                excel.Save();
                excel.Settings.UiLanguage = "fa";
                excel.QueueSave(); // snapshot against old base
                using (var word = new SettingsManager(path, false,
                           new FakeProtector()))
                {
                    word.Settings.HistoryMaxMessages = 777;
                    word.SetApiKey("groq", "sk-rotated-key");
                    word.Save();
                }
                excel.ReloadIfChanged();
                excel.FlushPendingSave();
            }
            using (var fresh = new SettingsManager(path, false,
                       new FakeProtector()))
            {
                check(fresh.Settings.UiLanguage == "fa" &&
                      fresh.Settings.HistoryMaxMessages == 777 &&
                      fresh.GetApiKey("groq") == "sk-rotated-key",
                    "net0437: queued flush after reload keeps remote changes + rotated key");
            }
        }

        // 12-14. Source-wired: privacy identity, blank-endpoint probe
        // guard, retry attempt clock, accumulator identity, resend
        // composition (those files are not all in this assembly).
        string privacy = Source("src", "OMNIX.Core", "AiGateway",
            "PrivacyGate.cs");
        check(privacy.Contains("ApprovalIdentity") &&
              privacy.Contains("CloudflareAccountId") &&
              privacy.Contains("endpoint.ApiType"),
            "net0437: privacy approval identity binds account + api type");
        string diagnostics = Source("src", "OMNIX.Core", "AiGateway",
            "ProviderDiagnostics.cs");
        check(diagnostics.Contains("BlankDisplayedEndpoint"),
            "net0437: blank displayed base URL probe guard wired");
        string resilience = Source("src", "OMNIX.Core", "AiGateway",
            "Resilience.cs");
        string gateway2 = Source("src", "OMNIX.Core", "AiGateway",
            "AiGateway.cs");
        check(resilience.Contains("onAttemptStart") &&
              gateway2.Contains("attempt => progress.BeginAttempt()"),
            "net0437: attempt clock starts after backoff wait");
        string client2 = Source("src", "OMNIX.Core", "AiGateway", "Http",
            "OpenAiCompatibleClient.cs");
        // capRenamed/toolsDropped were renamed to
        // flippedMaxTokens/usedTextFallback; same two
        // composing one-time resend repairs.
        check(client2.Contains("bool hasName") &&
              client2.Contains("flippedMaxTokens") &&
              client2.Contains("usedTextFallback") &&
              client2.Contains("sawChunk"),
            "net0437: accumulator prefix identity + composing resends wired");

        // 15. Incomplete multi-line SSE data is liveness.
        {
            int beats = 0;
            var stream = new System.IO.MemoryStream(
                System.Text.Encoding.UTF8.GetBytes(
                    "data: {\"choices\":[{\"delta\":\n" +
                    "data: {\"content\":\"hi\"}}]}\n\n" +
                    "data: [DONE]\n\n"));
            var lines = new List<string>();
            foreach (string line in SseLineReader.ReadDataLines(
                         stream, System.Threading.CancellationToken.None,
                         () => beats++))
                lines.Add(line);
            check(lines.Count == 2 && beats >= 1,
                "net0437: incomplete multi-line data event heartbeats");
        }
    }

    private sealed class FakeProtector : ISettingsProtector
    {
        public byte[] Protect(byte[] plain)
        {
            var result = new byte[plain.Length + 1];
            result[0] = 0xA5;
            for (int i = 0; i < plain.Length; i++)
                result[i + 1] = (byte)(plain[i] ^ 0x5A);
            return result;
        }
        public byte[] Unprotect(byte[] protectedBytes)
        {
            if (protectedBytes.Length == 0 || protectedBytes[0] != 0xA5)
                throw new InvalidOperationException("fake DPAPI failure");
            var result = new byte[protectedBytes.Length - 1];
            for (int i = 0; i < result.Length; i++)
                result[i] = (byte)(protectedBytes[i + 1] ^ 0x5A);
            return result;
        }
    }
}
