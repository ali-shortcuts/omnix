using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using OMNIX.Core.AiGateway;
using OMNIX.Core.AiGateway.Http;

// Round-3 provider regression tests: blocking/correctness defects only, over
// the pure types compiled into this project (ProviderProtocol incl. the
// stream tracker, SseLineReader, ProviderPresets). Adapter/gateway fixes
// that need net48/Office types are not covered here.
public static class Round3ProviderTests
{
    public static void Run(Action<bool, string> check)
    {
        // SafeInt must not throw on integers beyond Int64 (BigInteger).
        var huge = ProviderProtocol.ParseObjectBounded(
            "{\"index\":99999999999999999999999999,\"ok\":7,\"neg\":-3}");
        check(ProviderProtocol.SafeInt(huge["index"]) == null,
            "provider r3: SafeInt huge integer is null, not OverflowException");
        check(ProviderProtocol.SafeInt(huge["ok"]) == 7,
            "provider r3: SafeInt normal integer");
        check(ProviderProtocol.SafeInt(huge["neg"]) == -3,
            "provider r3: SafeInt negative integer");

        // BOM-prefixed whole-body JSON (some gateways) must parse.
        var bom = ProviderProtocol.ParseObjectBounded("\uFEFF{\"a\":1}");
        check(ProviderProtocol.SafeInt(bom["a"]) == 1,
            "provider r3: ParseObjectBounded strips BOM");

        // Mode parsing tolerates surrounding whitespace from settings.
        check(ProviderProtocol.ParseMode(" Anthropic ") == CustomApiMode.Anthropic,
            "provider r3: ParseMode trims whitespace (anthropic)");
        check(ProviderProtocol.ParseMode(" Gemini") == CustomApiMode.Gemini,
            "provider r3: ParseMode trims whitespace (gemini)");
        check(ProviderProtocol.ChatEndpoint(CustomApiMode.OpenAi,
                " https://api.example.com/v1/ ", "m", true) ==
            "https://api.example.com/v1/chat/completions",
            "provider r3: ChatEndpoint trims base url");

        // Reasoning parts must not leak into assistant text.
        var parts = ProviderProtocol.ParseObjectBounded(
            "{\"content\":[{\"type\":\"thinking\",\"text\":\"secret\"}," +
            "{\"type\":\"text\",\"text\":\"hello \"}," +
            "{\"type\":\"output_text\",\"text\":\"world\"}," +
            "{\"text\":\"!\"}]}");
        check(ProviderProtocol.ExtractOpenAiContent(parts["content"]) == "hello world!",
            "provider r3: ExtractOpenAiContent skips thinking parts");

        // Gemini thought parts are reasoning, not answer text.
        var gemini = ProviderProtocol.ParseObjectBounded(
            "{\"candidates\":[{\"content\":{\"parts\":[" +
            "{\"text\":\"reasoning\",\"thought\":true},{\"text\":\"answer\"}]}}]}");
        check(ProviderProtocol.ParseGeminiText(gemini) == "answer",
            "provider r3: ParseGeminiText skips thought parts");

        // Catalog parsing: trim ids, never emit an empty id.
        var geminiModels = ProviderProtocol.ParseGeminiModels(
            ProviderProtocol.ParseObjectBounded(
                "{\"models\":[{\"name\":\"models/\"}," +
                "{\"name\":\" models/gemini-x \",\"supportedGenerationMethods\":[\"generateContent\"]}," +
                "{\"name\":\"models/gemini-x\",\"supportedGenerationMethods\":[\"generateContent\"]}]}"));
        check(geminiModels.Count == 1 && geminiModels[0] == "gemini-x",
            "provider r3: ParseGeminiModels trims, dedupes, drops empty id");
        var dataModels = ProviderProtocol.ParseDataModels(
            ProviderProtocol.ParseObjectBounded(
                "{\"data\":[{\"id\":\" model-a \"},{\"id\":\"model-a\"},{\"id\":\"  \"}]}"));
        check(dataModels.Count == 1 && dataModels[0] == "model-a",
            "provider r3: ParseDataModels trims and dedupes ids");

        // Stream tracker: usage-only trailer after finish_reason is legal;
        // real content after terminal is still splicing and rejected.
        var tracker = new ProviderStreamTracker();
        JObject chunk;
        check(tracker.Observe(
                "{\"choices\":[{\"delta\":{\"content\":\"hi\"},\"finish_reason\":\"stop\"}]}",
                out chunk) == ProviderStreamEvent.Terminal,
            "provider r3: tracker terminal on finish_reason");
        check(tracker.Observe(
                "{\"choices\":[],\"usage\":{\"total_tokens\":3}}", out chunk) ==
                ProviderStreamEvent.Chunk && tracker.IsComplete,
            "provider r3: tracker accepts usage-only trailer after finish");
        check(tracker.Observe("[DONE]", out chunk) == ProviderStreamEvent.Terminal,
            "provider r3: tracker accepts [DONE] after usage trailer");

        var spliced = new ProviderStreamTracker();
        spliced.Observe(
            "{\"choices\":[{\"delta\":{\"content\":\"hi\"},\"finish_reason\":\"stop\"}]}",
            out chunk);
        check(spliced.Observe(
                "{\"choices\":[{\"delta\":{\"content\":\"more\"}}]}", out chunk) ==
                ProviderStreamEvent.Malformed,
            "provider r3: tracker rejects content after finish_reason");

        var errorAfter = new ProviderStreamTracker();
        errorAfter.Observe("{\"type\":\"message_stop\"}", out chunk);
        // net2307: a cleanup error trailer after a clean terminal
        // marker must not discard the complete answer.
        check(errorAfter.Observe("{\"type\":\"error\",\"error\":{\"type\":\"x\"}}",
                out chunk) == ProviderStreamEvent.Terminal &&
            errorAfter.IsComplete,
            "provider r3: trailing error after terminal does not discard finished response");

        // SSE reader: 1-byte drip must not corrupt split UTF-8 (Persian).
        string sse = "data: {\"t\":\"سلام\"}\r\n\r\ndata: [DONE]\n";
        var drip = new DripStream(Encoding.UTF8.GetBytes(sse));
        var lines = SseLineReader.ReadDataLines(drip, CancellationToken.None).ToList();
        check(lines.Count == 2 && lines[0].Contains("سلام") && lines[1] == "[DONE]",
            "provider r3: SSE drip preserves split UTF-8");

        // Over-sized error body keeps its head (routing signature) instead
        // of being discarded wholesale.
        string bigBody = "No endpoints available matching your guardrail " +
                         new string('x', 40000);
        using (var response = new HttpResponseMessage())
        {
            response.Content = new StringContent(bigBody, Encoding.UTF8);
            string err = SseLineReader.ReadErrorBodyAsync(response,
                CancellationToken.None).GetAwaiter().GetResult();
            check(err.StartsWith("No endpoints available") &&
                  err.Contains("[truncated]") && err.Length < 20000,
                "provider r3: error body truncated, signature retained");
        }

        // Presets: whitespace trim, case-SENSITIVE dedupe (distinct
        // ids differing only by case are distinct models), free first.
        check(ProviderPresets.Get(" kilo ") != null &&
              ProviderPresets.Get(" kilo ").Id == "kilo",
            "provider r3: Presets.Get trims id");
        var kilo = ProviderPresets.Get("kilo");
        var ordered = ProviderPresets.OrderModels(kilo,
            new List<string> { " paid-a ", "KILO-AUTO/FREE", "paid-a", "kilo-auto/free" });
        check(ordered.Count == 3 && ordered[0] == "kilo-auto/free" &&
              ordered[1] == "KILO-AUTO/FREE" && ordered[2] == "paid-a",
            "provider r3: OrderModels trims, dedupes case-sensitively, free first");
    }

    private sealed class DripStream : MemoryStream
    {
        public DripStream(byte[] bytes) : base(bytes) { }

        public override System.Threading.Tasks.Task<int> ReadAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return base.ReadAsync(buffer, offset, Math.Min(1, count), cancellationToken);
        }
    }
}
