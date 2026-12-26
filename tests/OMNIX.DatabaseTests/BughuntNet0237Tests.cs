using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;

// Provider/agent/settings particle hunt (net0237, 2026-12-24 02:37):
// sequential tool-call index reuse, SSE heartbeat classification,
// null-field embedded errors, closed tool block at EOF, fail-closed
// network retry, SavedModels set merge, MonitorFullChatText restrictive
// merge, unparseable endpoint secret strip, long/wide split redaction,
// provider-level health circuit, Ask-mode tool terminal. Mocked shapes
// only; no live provider, no real keys.
public static class BughuntNet0237Tests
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
        // ---- SSE heartbeat: blank keepalive yes, garbage no ----
        {
            int beats = 0;
            string sse = "\n\n\n" +
                "data: {\"choices\":[{\"delta\":{\"content\":\"hi\"},\"finish_reason\":\"stop\"}]}\n\n" +
                "data: [DONE]\n\n";
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(sse)))
            {
                var lines = SseLineReader.ReadDataLines(stream,
                    CancellationToken.None, () => beats++).ToList();
                check(lines.Count == 2 && beats >= 3,
                    "net0237: blank-line keepalives fire heartbeat");
            }
            beats = 0;
            string garbage = "<html>proxy</html>\nnot-a-field\n" +
                "data: {\"choices\":[{\"delta\":{\"content\":\"hi\"},\"finish_reason\":\"stop\"}]}\n\n" +
                "data: [DONE]\n\n";
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(garbage)))
            {
                var lines = SseLineReader.ReadDataLines(stream,
                    CancellationToken.None, () => beats++).ToList();
                check(lines.Count == 2 && beats == 2, // only the 2 dispatch blanks
                    "net0237: garbage lines never reset stall watchdog");
            }
        }

        // ---- Embedded error with only null/empty fields ----
        {
            check(!ProviderProtocol.HasEmbeddedError(JObject.Parse(
                      "{\"choices\":[{\"message\":{\"content\":\"ok\"}}]," +
                      "\"error\":{\"code\":null,\"message\":null}}")) &&
                  !ProviderProtocol.HasEmbeddedError(JObject.Parse(
                      "{\"error\":{\"message\":\"\",\"detail\":{}}}")) &&
                  ProviderProtocol.HasEmbeddedError(JObject.Parse(
                      "{\"error\":{\"message\":\"boom\"}}")) &&
                  ProviderProtocol.HasEmbeddedError(JObject.Parse(
                      "{\"error\":{\"code\":429}}")),
                "net0237: null-field error object keeps the answer");
        }

        // ---- EOF: closed omnix_tool block accepted, unclosed not ----
        {
            string closed = "```omnix_tool\n{\"tool\":\"read_sheet\",\"args\":{}}\n```";
            check(ProviderProtocol.ShouldAcceptEofWithoutTerminal(closed, false) &&
                  !ProviderProtocol.ShouldAcceptEofWithoutTerminal(
                      "```omnix_tool\n{\"tool\":\"read_sheet\"", false) &&
                  !ProviderProtocol.ShouldAcceptEofWithoutTerminal(
                      "```omnix_tool\nnot json\n```", false),
                "net0237: closed tool block at EOF, unclosed rejected");
        }

        // ---- Network retry fails closed without pre_send marker ----
        // (Resilience/OmnixException are not compiled into this test
        // project: OmnixErrors pulls WPF Strings. Source-pinned.)
        {
            string resilience = Source("src", "OMNIX.Core", "AiGateway",
                "Resilience.cs");
            check(resilience.Contains(
                      "HasExactDetailField(networkDetails,") &&
                  resilience.Contains("\"transport_phase\", \"pre_send\"") &&
                  resilience.Contains("Fail closed: only an explicit pre_send"),
                "net0237: network retry requires explicit pre_send");
        }

        // ---- SettingsMerge: SavedModels set + MonitorFullChatText ----
        {
            var merged = SettingsMerge.MergeSettings(
                JObject.Parse("{\"SavedModels\":{\"groq\":[\"base\"]}}"),
                JObject.Parse("{\"SavedModels\":{\"groq\":[\"base\",\"a\"]}}"),
                JObject.Parse("{\"SavedModels\":{\"groq\":[\"base\",\"b\"]}}"));
            var kept = (JArray)merged["SavedModels"]["groq"];
            check(kept.Count == 3 &&
                  kept.Values<string>().Contains("a") &&
                  kept.Values<string>().Contains("b"),
                "net0237: concurrent SavedModels keeps merge as set");
            var merged2 = SettingsMerge.MergeSettings(
                JObject.Parse("{\"SavedModels\":{\"groq\":[\"x\",\"y\"]}}"),
                JObject.Parse("{\"SavedModels\":{\"groq\":[\"y\"]}}"),
                JObject.Parse("{\"SavedModels\":{\"groq\":[\"x\",\"y\",\"z\"]}}"));
            var kept2 = (JArray)merged2["SavedModels"]["groq"];
            check(kept2.Count == 2 &&
                  !kept2.Values<string>().Contains("x") &&
                  kept2.Values<string>().Contains("z"),
                "net0237: SavedModels unkeep wins, remote keep survives");
            var merged3 = SettingsMerge.MergeSettings(
                JObject.Parse("{}"),
                JObject.Parse("{\"MonitorFullChatText\":true}"),
                JObject.Parse("{\"MonitorFullChatText\":false}"));
            check(merged3["MonitorFullChatText"].Value<bool>() == false,
                "net0237: MonitorFullChatText opt-out is restrictive-wins");
        }

        // ---- Unparseable endpoint secrets never persist ----
        {
            var settings = OmnixSettings.CreateDefaults();
            settings.CustomProvider.BaseUrl = "//user:s3cr3tpass@host.example/v1?key=abc123";
            settings.ClampLimits();
            check(!settings.CustomProvider.BaseUrl.Contains("s3cr3tpass") &&
                  !settings.CustomProvider.BaseUrl.Contains("abc123"),
                "net0237: scheme-relative endpoint secret stripped");
            settings.CustomProvider.BaseUrl = "host.example/v1?key=abc123#frag";
            settings.ClampLimits();
            check(settings.CustomProvider.BaseUrl == "host.example/v1",
                "net0237: schemeless endpoint query stripped");
        }

        // ---- Split redaction: long secret, wide wrap gaps ----
        {
            LogRedactor.ClearKnownSecretsForTests();
            try
            {
                string secret = new string('k', 40) + "Ab3dEf6h" +
                                new string('z', 60) + "Qw9Er8Ty" +
                                new string('m', 80); // 196 chars
                LogRedactor.RegisterKnownSecret(secret);
                var wrapped = new StringBuilder();
                for (int i = 0; i < secret.Length; i += 8)
                {
                    if (i > 0) wrapped.Append("\n    ");
                    wrapped.Append(secret.Substring(i,
                        Math.Min(8, secret.Length - i)));
                }
                string redacted = LogRedactor.Redact(
                    "my key is " + wrapped + " thanks");
                check(!redacted.Contains(secret.Substring(0, 8)) &&
                      redacted.Contains("<redacted-key>"),
                    "net0237: 196-char secret wrapped with indent redacted");
                string plain = LogRedactor.Redact(
                    "ordinary chat about spreadsheets and formulas");
                check(plain == "ordinary chat about spreadsheets and formulas",
                    "net0237: split redaction leaves ordinary text intact");
            }
            finally { LogRedactor.ClearKnownSecretsForTests(); }
        }

        // ---- Provider-level health circuit gates model routing ----
        {
            string health = Source("src", "OMNIX.Core", "AiGateway",
                "ProviderHealth.cs");
            check(health.Contains("providerState") &&
                  health.Contains("open = open || providerOpen") &&
                  health.Contains("PenaltyFor(providerState"),
                "net0237: probe circuit visible to provider+model routing");
        }

        // ---- Source-pinned: accumulator, auth header, Ask terminal ----
        {
            string client = Source("src", "OMNIX.Core", "AiGateway",
                "Http", "OpenAiCompatibleClient.cs");
            check(client.Contains("candidate.Index == index.Value") &&
                  client.Contains("accumulators[\"i\" + index.Value] = fresh") &&
                  client.Contains("content_block.text") &&
                  client.Contains("bare object, not a 1-element array"),
                "net0237: sequential index reuse routes to current call");
            check(client.Contains(
                      "TryAddWithoutValidation(\n                    \"Authorization\", \"Bearer \" + key)") &&
                  !client.Contains("AuthenticationHeaderValue(\"Bearer\", key)"),
                "net0237: base64-style keys with / and = build auth header");
            string gateway = Source("src", "OMNIX.Core", "AiGateway",
                "AiGateway.cs");
            check(gateway.Contains("ask_tool_call_blocked") &&
                  gateway.Contains("if (askMode && call != null)") &&
                  gateway.Contains("call == null && !askMode && !accessClarified"),
                "net0237: Ask tool call terminates, access repair gated");
            check(gateway.Contains(".Where(c => c != null).ToList()"),
                "net0237: null native tool-call entries filtered");
        }
    }
}
