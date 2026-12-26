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