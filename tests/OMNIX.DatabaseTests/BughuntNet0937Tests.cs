using Newtonsoft.Json.Linq;
using OMNIX.Core.Tools;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using OMNIX.Core.Agent;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;

// Provider/agent/settings particle hunt (net0937, 2026-12-24 09:37):
// compile-broken tip, unknown finish fail-open, probe ignoring finish,
// openrouter/free vision claim, Ollama null args, SSE event: truncation,
// phase names collapsing to context_read, pending loosening resurrecting
// after manual mode pick, export redaction leaking bare endpoints.
// Mocked/source shapes only; no live provider.
public static class BughuntNet0937Tests
{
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

    private static List<string> ReadSse(string text)
    {
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(text)))
            return SseLineReader.ReadDataLines(ms, CancellationToken.None).ToList();
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Tip compile break: braceless foreach with a declaration
        //    body (CS1023) in streaming tool materialization; the file
        //    is not in this test project's compile list, so only a
        //    source guard catches it here.
        {
            string client = ReadSource("src", "OMNIX.Core", "AiGateway",
                "Http", "OpenAiCompatibleClient.cs");
            check(client.Contains("foreach (var a in sequence)\n            {") ||
                  client.Contains("foreach (var a in sequence)\r\n            {"),
                "net0937: streaming materialize loop body is braced (tip compiles)");
        }

        // 2. SSE event: field between data: lines of one event must not
        //    dispatch the partial buffer (spec: only blank line does).
        {
            var events = ReadSse(
                "data: {\"choices\":[\n" +
                "event: chunk\n" +
                "data: {\"delta\":{\"content\":\"hi\"}}]}\n" +
                "\n" +
                "data: [DONE]\n\n");
            check(events.Count == 2 &&
                  events[0].Contains("\"content\":\"hi\"") &&
                  events[1] == "[DONE]",
                "net0937: sse event field mid-data does not truncate event");
        }

        // 3. Unknown finish reason beside a tool call must fail closed
        //    in the gateway, and the capability probe must not record
        //    Working/TextOnly for length/filter/error/unknown finishes.
        {
            string protocol = ReadSource("src", "OMNIX.Core", "AiGateway",
                "Http", "ProviderProtocol.cs");
            string gateway = ReadSource("src", "OMNIX.Core", "AiGateway",
                "AiGateway.cs");
            string diag = ReadSource("src", "OMNIX.Core", "AiGateway",
                "ProviderDiagnostics.cs");
            check(protocol.Contains("IsUnknownFinishReason") &&
                  gateway.Contains("IsUnknownFinishReason"),
                "net0937: unknown finish with tool call fails closed");
            check(diag.Contains("IsProbeSuccessFinish"),
                "net0937: probe requires success finish for Working/TextOnly");
        }

        // 4. openrouter/free alias must not claim vision by itself.
        {
            string adapter = ReadSource("src", "OMNIX.Core", "AiGateway",
                "Adapters", "OpenRouterAdapter.cs");
            int at = adapter.LastIndexOf("SupportsVisionNow", StringComparison.Ordinal);
            string body = at >= 0 ? adapter.Substring(at, Math.Min(400, adapter.Length - at)) : "";
            check(body.Length > 0 && !body.Contains("\"openrouter/free\""),
                "net0937: openrouter/free alias alone is not vision-capable");
        }

        // 5. Ollama arguments:null must decode to "{}", not "null".
        {
            string ollama = ReadSource("src", "OMNIX.Core", "AiGateway",
                "Adapters", "OllamaAdapter.cs");
            check(ollama.Contains("ToolArgumentsJson") &&
                  !ollama.Contains("args.ToString(Formatting.None)"),
                "net0937: ollama null arguments decode via ToolArgumentsJson");
        }

        // 6. Real phase names must not collapse to context_read (which
        //    resets the activity burst clock mid-request).
        {
            check(RequestPhaseTracker.NormalizePhase("provider_retry") == "retry" &&
                  RequestPhaseTracker.NormalizePhase("alignment_guard") != "context_read" &&
                  RequestPhaseTracker.NormalizePhase("execution_plan") != "context_read" &&
                  RequestPhaseTracker.NormalizePhase("intent_route") != "context_read",
                "net0937: retry/guard/plan/route phases keep their identity");
        }

        // 7. Manual mode pick must clear a pending model-confirmed
        //    loosening so it cannot resurrect later.
        {
            string chat = ReadSource("src", "OMNIX.Core", "Ui", "Views",
                "ChatView.xaml.cs");
            int at = chat.IndexOf("OnModeSelected", StringComparison.Ordinal);
            string body = at >= 0 ? chat.Substring(at, Math.Min(2400, chat.Length - at)) : "";
            check(body.Contains("PendingAgentMode = null") ||
                  body.Contains("PendingAgentMode=null"),
                "net0937: manual mode pick clears pending loosening");
        }

        // 8. Export redaction: bare intranet/ccTLD endpoints must not
        //    survive verbatim.
        {
            string exported = LogRedactor.RedactForExport(
                "endpoint nas-box:8443/v1 api.example.de:8443/v1 api.internal.example failed");
            check(!exported.Contains("nas-box") &&
                  !exported.Contains("api.example.de") &&
                  !exported.Contains("api.internal.example"),
                "net0937: export redacts bare intranet/cctld endpoints");
            // Filename protection stays: no port/path, common file
            // names are not eaten.
            string files = LogRedactor.RedactForExport(
                "opened settings.dat and report.xlsx ok");
            check(files.Contains("settings.dat") && files.Contains("report.xlsx"),
                "net0937: export keeps plain file names");
        }
        // ---- Backlog 9 (net0937 report), closed in integration ----
        // 1 first-token watchdog vs retry backoff and 8 queued-save
        // mutex-timeout requeue were fixed by net0837 (BeginBackoff /
        // FlushPendingSave requeue, tested there); 9 model-test
        // quadratic rebuild was coalesced in the v0.2 freeze
        // (ScheduleRenderModelList). Pins below keep them closed.
        {
            string gateway = ReadSource("src", "OMNIX.Core", "AiGateway",
                "AiGateway.cs");
            string manager = ReadSource("src", "OMNIX.Core", "Settings",
                "SettingsManager.cs");
            string settingsView = ReadSource("src", "OMNIX.Core", "Ui",
                "Views", "SettingsView.xaml.cs");
            string chat = ReadSource("src", "OMNIX.Core", "Ui", "Views",
                "ChatView.xaml.cs");
            string executor = ReadSource("src", "OMNIX.Core", "Tools",
                "ToolExecutor.cs");
            check(gateway.Contains("progress.BeginBackoff(delayMs)"),
                "net0937-backlog1: retry backoff pushes watchdog clocks");
            check(manager.Contains("_lastSaveRetryable") &&
                  manager.Contains("_pendingRetries"),
                "net0937-backlog8: queued save requeues on mutex timeout");
            check(settingsView.Contains("ScheduleRenderModelList();") &&
                  settingsView.Contains("_renderModelListTimer"),
                "net0937-backlog9: model-test renders coalesced, not per result");
            // 2 Ask->Plan loosening while busy: saved for next
            // request, running request pinned (no busy return/drop).
            check(chat.Contains("saved") &&
                  !chat.Contains("loosening mid-request: not applied"),
                "net0937-backlog2: busy loosening persisted for next request");
            // 3 terminal activity line must not reuse stale label.
            check(chat.Contains("IsTerminalExecutionPhase(phase)") &&
                  chat.Contains("rawOperation = phase;"),
                "net0937-backlog3: terminal line uses phase, not stale label");
            // 4 confirmation_wait on ordinary/settings/reconfirm paths.
            int confirmPhases = executor.Split(
                new[] { "ReportRequestPhase(\"confirmation_wait\"" },
                StringSplitOptions.None).Length - 1;
            check(confirmPhases >= 5,
                "net0937-backlog4: confirmation_wait reported on all paths");
            // 5 untouched empty key box must not wipe preserved key.
            check(settingsView.Contains("_apiKeySawNonEmptyEdit") &&
                  settingsView.Contains(
                      "key.Length == 0 && _apiKeySawNonEmptyEdit"),
                "net0937-backlog5: preserved wipe needs typed-then-cleared");
            // 6 settings-change TOCTOU recheck after confirmation.
            check(executor.Contains("changed_during_confirmation"),
                "net0937-backlog6: settings change rechecked after confirm");
        }

        // 7. Corrupt settings.dat: entering a key recovers the file
        //    (explicit credential save), key survives reload.
        {
            string dir = Path.Combine(Path.GetTempPath(),
                "omnix-net0937-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "settings.dat");
            File.WriteAllText(path, "not a settings file at all");
            using (var host = new SettingsManager(path, false,
                       new FakeProtector()))
            {
                check(host.DiskStateCorrupt,
                    "net0937-backlog7: corrupt file detected at load");
                host.SetApiKey("groq", "gsk-recovery-key-1234567890");
                check(host.LastSaveSucceeded && !host.DiskStateCorrupt,
                    "net0937-backlog7: entering key recovers corrupt file");
            }
            using (var host = new SettingsManager(path, false,
                       new FakeProtector()))
                check(host.GetApiKey("groq") ==
                      "gsk-recovery-key-1234567890",
                    "net0937-backlog7: recovered key survives reload");
        }

    }
}

// ---- Lane-side counterpart (post-freeze net lane, same cycle name,
// different checks): kept whole as BughuntNet0937LaneTests so neither side's
// checks are lost in the merge. ----

// Providers/modes/settings bug-hunt lane (2026-12-25 09:37): 09:07
// backlog (PrivacyGate reset/stale-Kind, local probe double-list,
// SettingsMerge pending pair, EndpointConfig getter mutation,
// deterministic resend, Ask redirect sentence, chunk-array
// terminal, Anthropic cache tokens).
public static class BughuntNet0937LaneTests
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
        // G1 backlog: Anthropic input_tokens EXCLUDES cache read/
        // creation tokens; prompt spend under-reported by the whole
        // cached prefix. OpenAI cached_tokens is a subset of
        // prompt_tokens and must NOT be added again (guard).
        int? prompt, completion;
        ProviderProtocol.ExtractUsage(JObject.Parse(
            "{\"usage\":{\"input_tokens\":10," +
            "\"cache_read_input_tokens\":900," +
            "\"cache_creation_input_tokens\":100,\"output_tokens\":5}}"),
            out prompt, out completion);
        check(prompt == 1010 && completion == 5,
            "net0937 usage: anthropic cache tokens counted in prompt");
        ProviderProtocol.ExtractUsage(JObject.Parse(
            "{\"message\":{\"usage\":{\"input_tokens\":10," +
            "\"cache_read_input_tokens\":90}}}"),
            out prompt, out completion);
        check(prompt == 100,
            "net0937 usage: message.usage cache tokens counted");
        ProviderProtocol.ExtractUsage(JObject.Parse(
            "{\"usage\":{\"prompt_tokens\":1000,\"completion_tokens\":5," +
            "\"prompt_tokens_details\":{\"cached_tokens\":900}}}"),
            out prompt, out completion);
        check(prompt == 1000,
            "net0937 usage: openai cached subset not double-counted (guard)");

        // G2 backlog: a build imperative in its OWN sentence after a
        // question sentence is a build request Ask must redirect;
        // the question marker only suppresses its own sentence.
        check(AgentModePolicy.AskBuildRedirect(
                  "How do I sort a column? Build a database for sales.") != null,
            "net0937 ask redirect: build sentence after question sentence");
        check(AgentModePolicy.AskBuildRedirect(
                  "How to build a database in Excel?") == null,
            "net0937 ask redirect: same-sentence how-to stays question (guard)");
        check(AgentModePolicy.AskBuildRedirect(
                  "چطور مرتب کنم؟ یک دیتابیس بساز") != null,
            "net0937 ask redirect: fa build after question sentence");

        // G3 backlog: PendingProviderId/PendingModel merged per-field
        // could splice one host's provider with the other host's
        // model — a pair nobody chose, applied at next request.
        var mergedPair = SettingsMerge.MergeSettings(
            JObject.Parse("{\"PendingProviderId\":\"groq\"," +
                          "\"PendingModel\":\"model-a\"}"),
            JObject.Parse("{\"PendingProviderId\":\"mistral\"," +
                          "\"PendingModel\":\"model-a\"}"),
            JObject.Parse("{\"PendingProviderId\":\"groq\"," +
                          "\"PendingModel\":\"model-b\"}"));
        check((string)mergedPair["PendingProviderId"] == "mistral" &&
              (string)mergedPair["PendingModel"] == "model-a",
            "net0937 settings merge: pending pair never spliced across hosts");
        var mergedRemotePair = SettingsMerge.MergeSettings(
            JObject.Parse("{\"PendingProviderId\":\"groq\"," +
                          "\"PendingModel\":\"model-a\",\"Language\":\"en\"}"),
            JObject.Parse("{\"PendingProviderId\":\"groq\"," +
                          "\"PendingModel\":\"model-a\",\"Language\":\"fa\"}"),
            JObject.Parse("{\"PendingProviderId\":\"mistral\"," +
                          "\"PendingModel\":\"model-b\",\"Language\":\"en\"}"));
        check((string)mergedRemotePair["PendingProviderId"] == "mistral" &&
              (string)mergedRemotePair["PendingModel"] == "model-b",
            "net0937 settings merge: untouched local takes remote pair whole (guard)");

        // G4 backlog: EndpointConfig getter MUTATED settings (null
        // config silently became the default on any read, then a
        // later save persisted an endpoint nobody entered), and an
        // unknown id returned the Custom endpoint.
        var settings = OmnixSettings.CreateDefaults();
        settings.CustomProvider = null;
        settings.AgentRouter = null;
        var custom = settings.EndpointConfig("custom");
        var router = settings.EndpointConfig("agentrouter");
        check(custom != null && router != null &&
              settings.CustomProvider == null &&
              settings.AgentRouter == null,
            "net0937 endpoint config: getter never mutates settings");
        check(settings.EndpointConfig("groq") == null &&
              settings.EndpointConfig(null) == null,
            "net0937 endpoint config: unknown id has no endpoint, not Custom's");

        // G5 backlog (source: PrivacyGate not compiled here): a
        // ResetSession during the confirmation dialog (document/
        // privacy change in another pane) was undone when the
        // dialog's remember re-added the identity; and a stale
        // Kind=Local on an endpoint-configured provider (endpoint
        // since changed to cloud) skipped confirmation entirely.
        string privacy = Source("src", "OMNIX.Core", "AiGateway",
            "PrivacyGate.cs");
        // Provenance (NET3): dialog generation local is
        // epochAtDialog (pinned by net0837/net1207); remember
        // still gated on _sessionGeneration == epochAtDialog.
        check(privacy.Contains("_sessionGeneration") &&
              privacy.Contains("epochAtDialog") &&
              privacy.Contains("_sessionGeneration == epochAtDialog"),
            "net0937 privacy: reset during dialog not undone by remember (source)");
        check(privacy.Contains("IsVerifiedLocal") &&
              privacy.Contains("EndpointClass.Loopback"),
            "net0937 privacy: endpoint Kind=Local re-verified loopback (source)");

        // G6 backlog (source): local probe listed models twice
        // (hint refresh + TestConnection) inside one 2s budget;
        // the second list could time out a healthy provider.
        // Provenance (NET3): probe now lists once directly on
        // its per-probe instance (net0137 pins this form) and
        // reuses that list for hint + availability inside the
        // same 2s CTS; no second list of either kind.
        int listCalls = 0, scanAt = 0;
        while ((scanAt = privacy.IndexOf(".ListModelsAsync(",
                   scanAt, StringComparison.Ordinal)) >= 0)
        { listCalls++; scanAt++; }
        check(listCalls == 1 &&
              privacy.Contains("p.ListModelsAsync(cts.Token)") &&
              privacy.Contains("TimeSpan.FromSeconds(2)") &&
              !privacy.Contains("TestConnectionAsync") &&
              !privacy.Contains("RefreshLocalModelHintAsync"),
            "net0937 local probe: one list inside the 2s budget (source)");

        // G7 backlog: deterministic exceptions (bad argument, bad
        // URI, parse failure) earned a generic resend of the heavy
        // request although they can never heal on retry. Unknown/
        // transport types keep their one defensive retry (guard).
        check(ProviderProtocol.IsDeterministicExceptionType("ArgumentException") &&
              ProviderProtocol.IsDeterministicExceptionType("UriFormatException") &&
              ProviderProtocol.IsDeterministicExceptionType("JsonReaderException") &&
              ProviderProtocol.IsDeterministicExceptionType("NotSupportedException"),
            "net0937 retry: deterministic exception types named");
        check(!ProviderProtocol.IsDeterministicExceptionType("HttpRequestException") &&
              !ProviderProtocol.IsDeterministicExceptionType("SocketException") &&
              !ProviderProtocol.IsDeterministicExceptionType(null),
            "net0937 retry: transport types keep defensive retry (guard)");
        string resilience = Source("src", "OMNIX.Core", "AiGateway",
            "Resilience.cs");
        check(resilience.Contains("IsDeterministicExceptionType"),
            "net0937 retry: generic catch consults deterministic list (source)");

        // G8 backlog: JSON chunk-array path had no terminal guard:
        // elements after finish_reason spliced a second answer/
        // tool call, unlike the SSE tracker. Usage-only trailer
        // stays allowed (guard via payload predicate).
        check(ProviderProtocol.ChunkHasPayload(JObject.Parse(
                  "{\"choices\":[{\"delta\":{\"content\":\"extra\"}}]}")) &&
              !ProviderProtocol.ChunkHasPayload(JObject.Parse(
                  "{\"choices\":[],\"usage\":{\"prompt_tokens\":3}}")),
            "net0937 chunk array: payload vs usage trailer distinguished");
        string client = Source("src", "OMNIX.Core", "AiGateway", "Http",
            "OpenAiCompatibleClient.cs");
        check(client.Contains("arrayTerminal") &&
              client.Contains("ChunkHasPayload(element)"),
            "net0937 chunk array: post-terminal payload rejected (source)");
    }
}
