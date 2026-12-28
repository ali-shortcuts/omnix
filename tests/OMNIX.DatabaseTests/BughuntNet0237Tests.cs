using System.Collections.Generic;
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
            // Provenance (NET3): index-reuse accumulator is now
            // `replacement` remapped via accumulators[key]
            // (pinned by net2037); same sequential routing.
            check(client.Contains("candidate.Index == index.Value") &&
                  client.Contains("accumulators[key] = replacement") &&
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

// ---- Lane-side counterpart (post-freeze net lane, same cycle name,
// different checks): kept whole as BughuntNet0237LaneTests so neither side's
// checks are lost in the merge. ----

// Provider/mode/settings bug-hunt lane (2026-12-25 02:37). Mocked shapes
// only; no live provider calls, no real keys.
public static class BughuntNet0237LaneTests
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

    private static string Feed(CumulativeDeltaMerger merger, params string[] deltas)
    {
        string text = "";
        foreach (string delta in deltas) text += merger.Append(delta);
        text += merger.Flush();
        return text;
    }

    private static int ReasoningCount(params string[] deltas)
    {
        var merger = new CumulativeDeltaMerger();
        int chars = 0;
        foreach (string delta in deltas) chars += merger.Append(delta).Length;
        chars += merger.Flush().Length;
        return chars;
    }

    public static void Run(Action<bool, string> check)
    {
        // ---- Short (<8 char) exact resend on cumulative gateways ----
        // "Hel" resent whole, then extended: the repeat was appended
        // ("HelHel") and the later cumulative chunk no longer matched
        // the accumulated text, duplicating the whole answer. The
        // ambiguous repeat is held one chunk; the next chunk decides.
        check(Feed(new CumulativeDeltaMerger(),
                  "Hel", "Hel", "Hello", "Hello world") == "Hello world",
            "net0237 short cumulative resend then extend merges once");
        check(Feed(new CumulativeDeltaMerger(),
                  "Hello", "Hello", "Hello world") == "Hello world",
            "net0237 5-char cumulative resend then extend merges once");
        // Legitimate short repeats survive: a following ordinary delta
        // or end-of-stream flush proves the repeat was real content.
        check(Feed(new CumulativeDeltaMerger(), "ha", "ha", "ha") == "hahaha" &&
              Feed(new CumulativeDeltaMerger(), "ab", "ab", "cd") == "ababcd" &&
              Feed(new CumulativeDeltaMerger(), "test", "test") == "testtest",
            "net0237 legitimate short repeats are preserved");
        // Held repeat, then a chunk extending the doubled text: the
        // repeat was content and the stream is cumulative from there.
        check(Feed(new CumulativeDeltaMerger(),
                  "Hel", "Hel", "HelHello") == "HelHello",
            "net0237 held repeat confirmed by doubled cumulative chunk");

        // ---- Reasoning char count on cumulative gateways ----
        // reasoningChars summed every chunk's full reasoning text, so a
        // cumulative gateway inflated it once per chunk. Counting only
        // merger suffixes gives the real reasoning length; ordinary
        // reasoning deltas count unchanged.
        check(ReasoningCount("think", "thinking", "thinking hard") ==
                  "thinking hard".Length &&
              ReasoningCount("think", "ing") == "thinking".Length &&
              ReasoningCount("think", "think", "thinking") ==
                  "thinking".Length,
            "net0237 reasoning chars count cumulative reasoning once");
        string client = Source("src", "OMNIX.Core", "AiGateway", "Http",
            "OpenAiCompatibleClient.cs");
        string gemini = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "GeminiAdapter.cs");
        string ollama = Source("src", "OMNIX.Core", "AiGateway",
            "Adapters", "OllamaAdapter.cs");
        check(client.IndexOf("reasoningMerger", StringComparison.Ordinal) >= 0 &&
              gemini.IndexOf("reasoningMerger", StringComparison.Ordinal) >= 0 &&
              ollama.IndexOf("reasoningMerger", StringComparison.Ordinal) >= 0,
            "net0237 client/gemini/ollama count reasoning via merger");
        check(client.IndexOf("textMerger.Flush()", StringComparison.Ordinal) >= 0 &&
              gemini.IndexOf("textMerger.Flush()", StringComparison.Ordinal) >= 0 &&
              ollama.IndexOf("textMerger.Flush()", StringComparison.Ordinal) >= 0,
            "net0237 stream end flushes held ambiguous repeat");

        // ---- Custom-Gemini thought parts counted as reasoning ----
        // The dedicated Gemini adapter counts thought parts; the custom
        // Gemini client path dropped them, reporting reasoningChars=0.
        var root = JObject.Parse(
            "{\"candidates\":[{\"content\":{\"parts\":[" +
            "{\"text\":\"secret plan\",\"thought\":true}," +
            "{\"text\":\"visible answer\"}]}}]}");
        check(ProviderProtocol.ParseGeminiThoughtText(root) == "secret plan" &&
              ProviderProtocol.ParseGeminiText(root) == "visible answer",
            "net0237 gemini thought text extracted separately from answer");
        check(client.IndexOf("ParseGeminiThoughtText",
                  StringComparison.Ordinal) >= 0,
            "net0237 custom-gemini path counts thought reasoning");

        // ---- Error classification: permanent 5xx vs 425 ----
        // 501/505/510/511 are deterministic (not implemented / HTTP
        // version / not extended / captive-portal auth): classifying
        // them provider_unavailable earned two resends of the heavy
        // request plus a circuit cooldown. 425 Too Early explicitly
        // means retry later, yet was never retried.
        check(ProviderProtocol.CategoryForHttpStatus(501) != "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(505) != "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(510) != "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(511) != "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(503) == "provider_unavailable" &&
              ProviderProtocol.CategoryForHttpStatus(529) == "provider_unavailable",
            "net0237 permanent 5xx not retryable-unavailable, transient stays");
        check(ProviderProtocol.CategoryForHttpStatus(425) == "provider_unavailable",
            "net0237 425 too-early is retryable");

        // ---- Max-tokens parameter-name rejection, single-name body ----
        // Detection required BOTH parameter names in the 400 body; a
        // gateway naming only the rejected parameter never triggered
        // the flip resend and failed every capped request permanently.
        // A value-too-large 400 mentioning both names must not flip.
        check(ProviderProtocol.LooksLikeMaxTokensRejection(400,
                  "'max_completion_tokens' is not supported for this model") &&
              ProviderProtocol.LooksLikeMaxTokensRejection(400,
                  "Unknown parameter: max_tokens") &&
              ProviderProtocol.LooksLikeMaxTokensRejection(422,
                  "max_tokens is unsupported for this model"),
            "net0237 single-name max-tokens rejection detected");
        check(!ProviderProtocol.LooksLikeMaxTokensRejection(400,
                  "max_tokens value too large; maximum max_completion_tokens is 4096") &&
              !ProviderProtocol.LooksLikeMaxTokensRejection(400,
                  "max_completion_tokens exceeds the model limit"),
            "net0237 max-tokens value error does not flip parameter name");

        // ---- Non-comment SSE keepalives heartbeat the watchdog ----
        // Only ": comment" keepalives surfaced as heartbeats; a gateway
        // keepaliving with bare event:/id:/retry: frames through long
        // reasoning prefill looked stalled and was killed.
        int heartbeats = 0;
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(
                   "event: ping\n\nid: 42\nretry: 1000\ndata: {\"a\":1}\n\n")))
        {
            var lines = new List<string>(SseLineReader.ReadDataLines(
                ms, CancellationToken.None, () => heartbeats++));
            check(heartbeats >= 3 && lines.Count == 1,
                "net0237 event/id/retry keepalive frames heartbeat");
        }
        // Ollama NDJSON blank keepalive lines likewise.
        int ndHeartbeats = 0;
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(
                   "\n\n{\"done\":true}\n")))
        {
            var lines = new List<string>(SseLineReader.ReadNdjsonLines(
                ms, CancellationToken.None, () => ndHeartbeats++));
            check(ndHeartbeats == 2 && lines.Count == 1,
                "net0237 ndjson blank keepalive lines heartbeat");
        }
        check(ollama.IndexOf("ReadNdjsonLines(stream, ct,",
                  StringComparison.Ordinal) >= 0,
            "net0237 ollama wires ndjson heartbeat to watchdog");

        // ---- Explicit selection supersedes unseen remote pending ----
        // Host B saved a pending switch; host A (base still pre-pending)
        // explicitly selects another provider, cancelling pending to
        // null — identical to base, so the merge resurrected B's
        // pending switch over A's latest explicit pick.
        var mergedPick = OMNIX.Core.Settings.SettingsMerge.MergeSettings(
            JObject.Parse("{\"SelectedProviderId\":\"groq\",\"PendingProviderId\":null,\"PendingModel\":null,\"Models\":{\"groq\":\"m1\"}}"),
            JObject.Parse("{\"SelectedProviderId\":\"gemini\",\"PendingProviderId\":null,\"PendingModel\":null,\"Models\":{\"groq\":\"m1\",\"gemini\":\"g1\"}}"),
            JObject.Parse("{\"SelectedProviderId\":\"groq\",\"PendingProviderId\":\"groq\",\"PendingModel\":\"model-x\",\"Models\":{\"groq\":\"m1\"}}"));
        check((string)mergedPick["SelectedProviderId"] == "gemini" &&
              mergedPick["PendingProviderId"].Type == JTokenType.Null &&
              mergedPick["PendingModel"].Type == JTokenType.Null,
            "net0237 explicit selection drops unseen remote pending switch");
        // No local selection change: remote pending survives as before.
        var mergedIdle = OMNIX.Core.Settings.SettingsMerge.MergeSettings(
            JObject.Parse("{\"SelectedProviderId\":\"groq\",\"PendingProviderId\":null,\"PendingModel\":null,\"UiLanguage\":\"en\"}"),
            JObject.Parse("{\"SelectedProviderId\":\"groq\",\"PendingProviderId\":null,\"PendingModel\":null,\"UiLanguage\":\"fa\"}"),
            JObject.Parse("{\"SelectedProviderId\":\"groq\",\"PendingProviderId\":\"groq\",\"PendingModel\":\"model-x\",\"UiLanguage\":\"en\"}"));
        check((string)mergedIdle["PendingProviderId"] == "groq" &&
              (string)mergedIdle["PendingModel"] == "model-x",
            "net0237 remote pending kept when selection untouched locally");
    }
}
